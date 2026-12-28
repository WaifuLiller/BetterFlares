# A stretch of flare trail (32 m, periodic along z), y up, left to itself for 16 s in lightly turbulent air. Three grids, coarser and wider with age.
#   blender -b --factory-startup --python trail_sim.py -- name=trail [lay=file of the smoke as the head left it] [puff=1]
import sys,time,os; sys.path.insert(0,'E:/FlareCache/sim')
from pgas import *; gpu.init()
A=dict(a.split('=',1) for a in sys.argv[sys.argv.index('--')+1:] if '=' in a); arg=lambda k,d:type(d)(A.get(k,d))
PUFF=arg('puff',0); L=16. if PUFF else 32.; rng=np.random.default_rng(arg('seed',5)); OUT='E:/FlareCache/sim/raw/'; os.makedirs(OUT,exist_ok=True); NAME=A.get('name','trail')
EXT=arg('ext',4.05)     # m: smoke per metre of trail, as extinction added up over the cross-section
BUOY=arg('buoy',.25)   # m3/s2: buoyancy per metre of trail = 9.81 * heat per metre / (air density * 1005 * 290)
AMB=arg('amb',.22)     # m/s: speed of the air's own turbulence, per axis
# cells per metre, cells across, until age
ST=[(64,128,arg('a0',.3)),(32,128 if PUFF else 160,arg('a1',1.3)),(16,256,arg('a2',5.)),(12,256,16.01)]
AGES=[.1,.25,.5,1,2,4,8,16] if not PUFF else list(.1*160**(np.arange(64)/63))
BOX=16.
def turbulence(c=8):
    # Random smooth motion of the air, periodic in a 16x16xL box, k^-5/3, nothing squeezed.
    nz,ny=int(L*c),int(BOX*c); k=np.stack(np.meshgrid(np.fft.fftfreq(nz,1/c),np.fft.fftfreq(ny,1/c),np.fft.fftfreq(ny,1/c),indexing='ij')[::-1])*2*np.pi
    K=np.sqrt((k**2).sum(0)); K[0,0,0]=1; amp=K**(-11/6)/(1+(2*np.pi/arg('eddy',9.)/K)**4); amp[0,0,0]=0; amp*=np.exp(-(K/(c*1.6))**2)
    f=np.fft.fftn(rng.standard_normal((3,nz,ny,ny)),axes=(1,2,3))*amp; f-=k*(k*f).sum(0)/K**2; v=np.fft.ifftn(f,axes=(1,2,3)).real; v*=AMB/np.sqrt((v**2).mean()); return v.transpose(1,2,3,0).astype('f4'),(ny,ny,nz)
turb,tn=turbulence()
def kernels(g):
    g.mk('air',[('V',F3),('T',F3)],[('O','RGBA16F','WRITE')],'float h;float amt;float all_;float sh','''
void main(){vec3 a=(vec3(P3)+.5)*h;vec3 mid=vec3(NN.xy*.5,0)*h;vec3 r=vec3(0);for(int i=0;i<3;i++){vec3 e=vec3(0);e[i]=.5*h;vec3 q=(a-e-mid+vec3(8,8,0)+sh*vec3(.31,.17,.53))/vec3(16,16,LL);r[i]=texture(T,q)[i];}
vec2 s=abs(a.xy-mid.xy)/mid.x;float w=smoothstep(1.,.8,max(s.x,s.y));vec4 v=texelFetch(V,P3,0);imageStore(O,P3,vec4(v.xyz*all_+amt*w*r,0));}'''.replace('LL','%.1f'%L))
    g.mk('scene',[('V',F3),('S',F3)],[('O','RGBA16F','WRITE'),('So','RGBA16F','WRITE')],'float dt;float mean_;float h','''
void main(){vec4 v=texelFetch(V,P3,0),q=texelFetch(S,P3,0);v.y+=dt*9.81*(.5*(q.y+texelFetch(S,wr(P3-ivec3(0,1,0),ivec3(NN)),0).y)-mean_);
vec2 s=abs(vec2(P3.xy)+.5-NN.xy*.5)/(NN.xy*.5);float w=smoothstep(.86,1.,max(s.x,s.y));v.xyz*=1.-w*min(1.,dt*3.);q*=1.-w*min(1.,dt*20.);imageStore(O,P3,v);imageStore(So,P3,q);}''')
def resample(a,h0,h1,n1):
    # Onto the next grid, middle on middle; averaged when it gets coarser.
    for ax,m in((0,n1[2]),(1,n1[1]),(2,n1[0])):
        n0=a.shape[ax]; r=h1/h0; k=max(1,int(np.ceil(r))*2); out=0
        for j in range(k):
            x=(np.arange(m)+(j+.5)/k)*r-.5; x=x if ax==0 else x+(n0-m*r)/2; i=np.floor(x).astype(int); f=(x-i).astype('f4'); sh=[1]*a.ndim; sh[ax]=m; f=f.reshape(sh)
            if ax==0: p,q=np.take(a,i%n0,0),np.take(a,(i+1)%n0,0)
            else:
                ok=((i>=0)&(i+1<n0)).reshape(sh); p,q=np.take(a,np.clip(i,0,n0-1),ax)*ok,np.take(a,np.clip(i+1,0,n0-1),ax)*ok
            out=out+p*(1-f)+q*f
        a=(out/k).astype('f4')
    return a
def noise3(n,cell,seed,lo,hi):
    # Smooth periodic noise with sizes between lo and hi metres, spread 1
    r=np.random.default_rng(seed); k=[np.fft.fftfreq(m,cell) for m in n]; K=np.sqrt(k[0][:,None,None]**2+k[1][None,:,None]**2+k[2][None,None,:]**2)+1e-9; f=np.fft.fftn(r.standard_normal(n))*np.exp(-(K*lo)**2)*(1-np.exp(-(K*hi)**2))/K**1.4; v=np.fft.ifftn(f).real; return (v/v.std()).astype('f4')
def lay(n,h):
    # Rough stand-in for the smoke as the head leaves it: a ragged thread, moving after the flare. (Replaced by the simulated one: lay=)
    nz,ny,nx=n[2],n[1],n[0]; z=(np.arange(nz)+.5)*h; y=(np.arange(ny)+.5-ny/2)*h; r=np.sqrt(y[:,None]**2+y[None]**2)[None]
    N=[noise3((nz,ny,nx),h,11+i,.06,.6) for i in range(5)]; rad=arg('rad',.13)*(1+.35*N[0]); s=1/(1+np.exp((r-rad)/.03))*np.clip(1+.5*N[1],.1,3)
    if PUFF: s=s*np.exp(-((z-L/2)/.22)**4)[:,None,None]
    v=np.stack([s*N[2]*1.6,s*N[3]*1.6,s*(arg('push',3.)+1.6*N[4])],-1); return s,s,v
def relay(a,h0,n,h):
    # The flame's exit plane is finer across than along: 2048 layers of 1/64 m.
    from scipy_free import resample_to
    f=lambda q:resample_to(q,h0,h0,h,q.shape[0],n[0],(0,0,None))
    a=np.stack([f(a[...,i]) for i in range(3)],-1) if a.ndim==4 else f(a)
    if PUFF: i=int(arg('at',10.)*64); a=np.roll(a,512-i-14,0)[:1024]; x=(np.arange(n[0])+.5-n[0]/2)*h; w=1/(1+np.exp((np.abs(np.arange(1024)[:,None,None]+.5-512+7*noise3((1024,n[1],n[0]),h,8,.09,.8))-15-8*np.exp(-(x[:,None]**2+x[None]**2)/.03)[None])/2.5)).astype('f4'); a=a*(w if a.ndim==3 else w[...,None])
    if not PUFF:
        # The pellet burns unevenly and, tumbling, throws its smoke to one side and the other: irregular, 1 to 5 m.
        m=len(a); w=np.fft.fftfreq(m,h); r=np.random.default_rng(arg('seed',5)*7+3); a=np.roll(a,int(arg('roll',0.)*64),0)
        def wave(): x=np.fft.ifft(np.fft.fft(r.standard_normal(m))*np.exp(-(np.abs(w)*.8)**2)*(1-np.exp(-(w*5)**2))).real; return x/x.std()
        W=[wave() for _ in range(3)]; load=np.exp(arg('uneven',.6)*W[0]); load/=load.mean(); sh=(-1,)+(1,)*(a.ndim-1)
        if a.ndim==3: a=a*load.reshape(sh).astype('f4')
        else:
            x=(np.arange(n[0])+.5-n[0]/2)*h; R=np.exp(-(x[:,None]**2+x[None]**2)/.07)
            for j in(0,1): a[...,j]+=(arg('side',.7)*W[1+j][:,None,None]*R).astype('f4')
    return a
t0=time.time(); old=None; h0=None; age=.05; ai=0
for si,(cpm,nx,until) in enumerate(ST):
    h=1/cpm; n=(nx,nx,int(L*cpm)); g=Gas(n,h); kernels(g); T=g.tex(tn,'RGBA16F',np.concatenate([turb,np.zeros(turb.shape[:3]+(1,),'f4')],-1))
    if old is None:
        if 'lay' in A: z=np.load(A['lay']); s,q,v=[relay(z[k].astype('f4'),float(z['h']),n,h) for k in('s','q','v')]; age=float(z['age'])
        else: s,q,v=lay(n,h)
        lz=.44 if PUFF else L; s=s*(EXT*lz/(s.sum()*h**3)); q=q*(BUOY/9.81*lz/(q.sum()*h**3))
    else: s,q,v=[resample(a,h0,h,n) for a in old]
    mean=float(q.mean()); Z=np.zeros(s.shape,'f4'); g.S=g.tex(n,'RGBA16F',np.stack([s,q,Z,Z],-1)); g.V=g.tex(n,'RGBA16F',np.concatenate([v,Z[...,None]],-1))
    if old is None: g.run('air',V=g.V,T=T,O=('i',g.V1),h=h,amt=1.,all_=1.,sh=0.); g.V,g.V1=g.V1,g.V
    else:
        # The air outside the last grid comes in with its own turbulence.
        a=g.tex(n,'RGBA16F'); g.run('air',V=g.V,T=T,O=('i',a),h=h,amt=1.,all_=0.,sh=0.); o=g.get(a)[...,:3]; c=(np.abs(np.arange(nx)+.5-nx/2)*h)/(W0/2); m=np.maximum(c[:,None],c[None]); w=np.clip((.95-m)/.25,0,1); w=(w*w*(3-2*w))[None,...,None]; v=v*w+o*(1-w); g.V=g.tex(n,'RGBA16F',np.concatenate([v,Z[...,None]],-1).astype('f4')); del a
    g.project(4)
    def scene(g,dt):
        g.run('scene',V=g.V,S=g.S,O=('i',g.V1),So=('i',g.S1),dt=dt,mean_=mean,h=h); g.V,g.V1=g.V1,g.V; g.S,g.S1=g.S1,g.S
        g.run('air',V=g.V,T=T,O=('i',g.V1),h=h,amt=dt/arg('keep',7.),all_=1.,sh=age); g.V,g.V1=g.V1,g.V
    k=0; vmax=float(np.abs(v).max())+.3; m0=g.blocks()[:2]; gain=1.
    while age<until-1e-6 and ai<len(AGES):
        dt=max(1e-5,min(1.2*h/vmax,1/30,until-age,max(1e-5,AGES[ai]-age))); g.step(dt,scene,mix=arg('mix',.15 if PUFF else .025)); age+=dt; k+=1
        if k%4==0: a_,b_,vmax=g.blocks(); vmax+=.1; gain*=a_/m0[0]; g.run('scale',S=g.S,O=('i',g.S1),a=float(m0[0]/a_),b=float(m0[1]/b_)); g.S,g.S1=g.S1,g.S
        while ai<len(AGES) and age>=AGES[ai]-1e-5:
            a=g.get(g.S)[...,0]; m=a.sum(); X=(np.arange(nx)+.5-nx/2)*h; Y=a.sum((0,1)),a.sum((0,2)); cx,cy=[(p*X).sum()/m for p in Y]; rx,ry=[np.sqrt((p*(X-c)**2).sum()/m) for p,c in zip(Y,(cx,cy))]
            np.savez(f'{OUT}{NAME}_{ai:02d}.npz',d=a.astype('f2'),h=h,age=AGES[ai],cx=cx,cy=cy)
            if not PUFF or ai%7==0: print('AGE %.2f h %.4f soot %.3f m, max %.2f /m, centre x %.2f y %.2f, spread %.2f %.2f, fastest %.1f, gained %.2f, %d steps %.0f s nan %d'%(age,h,m*h**3/L,a.max(),cx,cy,rx,ry,vmax,gain,k,time.time()-t0,np.isnan(a).sum()),flush=True)
            ai+=1
    if si<len(ST)-1: S=g.get(g.S); old=(S[...,0],S[...,1],g.get(g.V)[...,:3]); h0=h; W0=nx*h
print('SIM %.0f s'%(time.time()-t0))
