# Bakes trail.npz + flame.npz into data/ribbon.gz for RibbonLook.   python bake.py [folder]
#   smoke  BC4   [across 4x4 tiles, along]: density of two different stretches of trail at 8 ages each, scaled so that the visible radius is 1
#   shade  RGBA8 half across, quarter along: optical depth a, bx, by from each point to the open air: depth(dir) = (a + bx dx + by dy)/sin(angle to trail)
#   flame  BC5   [4x32 tiles, along]: smoke, heat; 32 frames each at 150, 40, 22 and 8 m/s
import numpy as np, gzip, struct, sys, os
src0=sys.argv[1] if len(sys.argv)>1 else 'E:/FlareCache/out'; out='E:/FlareCache/ribbon/data/ribbon.gz'
HALF=1.7; N=64; Z=512
def resample(a,axis,pos,wrap=False):
    n=a.shape[axis]; i=np.floor(pos).astype(int); f=(pos-i).astype('f4'); sh=[1]*a.ndim; sh[axis]=-1; f=f.reshape(sh)
    if wrap: return np.take(a,i%n,axis)*(1-f)+np.take(a,(i+1)%n,axis)*f
    ok=((i>=0)&(i<n-1)).astype('f4').reshape(sh); return (np.take(a,np.clip(i,0,n-1),axis)*(1-f)+np.take(a,np.clip(i+1,0,n-1),axis)*f)*ok
def half(a): s=a.shape; return a.reshape(s[:-3]+(s[-3]//2,2,s[-2]//2,2,s[-1]//2,2)).mean((-5,-3,-1))
def soft(a): # light also seeps sideways: 3-wide blur across, wider along
    for ax,k in((1,1),(2,1),(0,2)):
        for _ in range(k): p=np.pad(a,[(1,1) if x==ax else (0,0) for x in range(3)],'wrap' if ax==0 else 'edge'); n=a.shape[ax]; a=(np.take(p,np.arange(n),ax)+2*a+np.take(p,np.arange(n)+2,ax))/4
    return a
def grid(n): return (np.arange(n)+.5)/n*2-1
def tiles(a,cols):
    k,z,y,x=a.shape[:4]; rows=k//cols; a=np.moveaxis(a,1,3); t=np.zeros((rows*y,cols*x,z)+a.shape[4:],a.dtype)
    for i in range(k): r,c=divmod(i,cols); t[r*y:(r+1)*y,c*x:(c+1)*x]=a[i]
    return t
def bc4(t): # [d,h,w] 0..1 -> 8 bytes for each 4x4
    t=t*255; d,h,w=t.shape; b=t.reshape(d,h//4,4,w//4,4).transpose(0,1,3,2,4).reshape(-1,16); hi=np.ceil(b.max(1)); lo=np.floor(b.min(1)); s=np.maximum(hi-lo,1e-6)
    q=np.rint((hi[:,None]-b)/s[:,None]*7).astype('u8'); idx=np.where(q==0,0,np.where(q==7,1,q+1)).astype('u8'); idx[hi==lo]=0
    v=hi.astype('u8')|(lo.astype('u8')<<np.uint64(8))
    for i in range(16): v|=idx[:,i]<<np.uint64(16+3*i)
    return v
PIECES=[dict(np.load(f'{src0}/{n}.npz')) for n in('trail','trail2')]; ages=PIECES[0]['age']; per=PIECES[0]['d'].shape[1]*float(PIECES[0]['cell_z'])
fade=1-np.clip((np.maximum(*np.meshgrid(abs(grid(N)),abs(grid(N))))-.86)/.12,0,1); D=[];S=[];scale=[]
# Up to 1 s the simulation has only a few cells across the trail. There the smoke of 1 s stands in, shrunk, from other places along the
# trail; from 2 s on it is really the same smoke growing older.
FROM=[(3,.31),(3,.63),(3,.17),(3,.81),(4,0),(5,0),(6,0),(7,0)]; period=[]
fit=lambda a:.15+.65*a**.68      # visible radius in the shader
for n,(src,shift) in enumerate(FROM*2):
    i=n%8; d=PIECES[n//8]['d']; cxy=PIECES[n//8]['cell_xy'];
    q=np.roll(np.maximum(d[src].astype('f4'),0),int(shift*d.shape[1]),0); q=q if i%2==0 or i>3 else q[:,::-1,:]; nz,ny,nx=q.shape; m=q.mean(0); yy,xx=np.mgrid[:ny,:nx]; cy,cx=(m*yy).sum()/m.sum(),(m*xx).sum()/m.sum()
    # visible radius: half the width where the depth, typical of any one spot along the trail, is over 15% of the middle's
    side=q.sum(1); top=side.max(1,keepdims=True); R=.5*np.mean([(side>.15*top).sum(1).mean(),(q.sum(2)>.15*q.sum(2).max(1,keepdims=True)).sum(1).mean()]); 
    R=max(R, 1.3*np.sqrt((m*((yy-cy)**2+(xx-cx)**2)).sum()/m.sum()))
    g=grid(N)*HALF*R; zp=(np.arange(Z)+.5)*nz/Z-.5; r=resample(q,0,zp,True); r=resample(r,1,cy+g); r=resample(r,2,cx+g)*fade
    dA=(2*HALF/N)**2; r/=r.sum((1,2)).mean()*dA; top=np.quantile(r[r>r.max()*.02],.9995)
    print(f'age {ages[i]:5} R {R:.1f} cells = {R*cxy[src]:.2f} m, period {per:.1f} m, top {top:.2f}, unevenness along {r.sum((1,2)).std()*dA:.2f}')
    r=np.clip(r/top,0,1); D.append(r); scale.append(top); period.append(per*1.08 if i>3 else per*fit(ages[i])/(R*cxy[src]))
    h=half(r)*top; h=(h[0::2]+h[1::2])/2; ds=2*HALF/(N//2); T=[]
    for ax in(2,1): c=np.cumsum(h,ax)*ds-h*ds*.5; T+=[h.sum(ax,keepdims=True)*ds-c, c]   # towards +, towards -
    T=[soft(q) for q in T]; s=np.stack([sum(T)/4,(T[0]-T[1])/2,(T[2]-T[3])/2],-1); S.append((np.roll(s,1,0)+2*s+np.roll(s,-1,0))/4)
D=np.array(D,'f4'); S=np.array(S,'f4'); sc=float(np.quantile(abs(S),.9999)); S=np.clip(S/sc,-1,1); S[...,1:]=S[...,1:]*.5+.5; S=np.concatenate([S,S[...,:1]*0],-1)
f=np.load(src0+'/flame.npz'); FZ,FN,FF=96,32,32; Z0=.12
def flame(c,short):      # the part of the simulated box that is kept: from 0.12 m to its end, and as wide as the hot smoke needs
    a=f['d_'+c]; h=float(f['cell_'+c]); hd=f['head_'+c]; Z1=a.shape[1]*h; HX=min(.5,a.shape[2]*h/2); a=a[np.arange(FF)*a.shape[0]//FF].astype('f4')
    print('flame',c,a.shape,'cell',h,'m, smoke 99.5%',round(float(np.quantile(a[...,0][a[...,0]>.05],.995)),1),'heat',a[...,1].max())
    a=resample(a,1,(Z0+(np.arange(FZ)+.5)/FZ*(Z1-Z0))/h-.5)
    for ax,o in((2,hd[1]),(3,hd[0])): a=resample(a,ax,a.shape[ax]/2-.5+(o+grid(FN)*HX)/h)
    a[...,0]/=SOOT; a[...,1]/=1.2
    fz=np.clip((np.arange(FZ)+1)/4,0,1)*(1-np.clip((np.arange(FZ)/FZ-.7)/.3,0,1)); fx=1-np.clip((abs(grid(FN))-.75)/.2,0,1)
    rr=np.hypot(*np.meshgrid(grid(FN),grid(FN))); a[...,0]=np.maximum(a[...,0]*fz[None,:,None,None]-.35*np.clip((rr-.6)/.35,0,1)**2,0)*(rr<.98); return np.clip(a,0,1), [(Z1-Z0)*short,HX,(float(hd[2])-Z0)*short,float(f['dt_'+c])*64]
SOOT=40.; cs=[flame('fast',.75),flame('slow',1),flame('mid',1),flame('low',1)]; F=np.concatenate([c[0] for c in cs]); fm=sum((c[1] for c in cs),[])
def mips(a,cols,n,kind):
    r=b''
    for i in range(n):
        q=tiles(a,cols); r+= bc4(q).tobytes() if kind=='bc4' else np.stack([bc4(q[...,0]),bc4(q[...,1])],-1).tobytes() if kind=='bc5' else (q*255+.5).astype('u1').tobytes()
        a=half(a) if a.ndim==4 else np.moveaxis(half(np.moveaxis(a,-1,0)),0,-1)
    return r
total=0
with gzip.open(out,'wb',6) as g:
    g.write(struct.pack('<8i',0x52494243,8,Z,N,FZ,FN,FF,Z//4)); g.write(struct.pack('<4f',HALF,sc,SOOT,per)); g.write(np.array([ages,scale[:8],scale[8:],period[:8],period[8:]],'<f4').tobytes()); g.write(np.array(fm,'<f4').tobytes())
    for b in(mips(D,4,5,'bc4'),mips(S,4,3,'raw'),mips(F,4,4,'bc5')): g.write(struct.pack('<i',len(b))); g.write(b); print(round(len(b)/1e6,2),'MB'); total+=len(b)
print('graphics memory',total/1e6,'MB, file',os.path.getsize(out)/1e6,'MB; shade scale',sc,'flame metres',fm)
