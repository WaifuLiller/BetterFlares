# A burning flare pellet (2.5 x 5 x 13 cm, tumbling) in an air stream along +z, y up. Records a looping flame, and the smoke that passes a plane behind it.
#   blender -b --factory-startup --python flame_sim.py -- name=fast u=150
import sys,time,os; sys.path.insert(0,'E:/FlareCache/sim')
from pgas import *; gpu.init()
A=dict(a.split('=',1) for a in sys.argv[sys.argv.index('--')+1:] if '=' in a); arg=lambda k,d:type(d)(A.get(k,d))
U=arg('u',150.); NAME=A.get('name','fast'); h=arg('h',.0075); n=(arg('nx',128),arg('nx',128),arg('nz',384)); FR=64; K=arg('blend',6); HZ=arg('head',.35); HY=arg('heady',0.)
FDT=arg('fdt',.002); LOOP=FR*FDT; LAY=arg('lay',0); LH=1/64
g=Gas(n,h,U); per=max(1,int(np.ceil(FDT*U/(arg('cfl',2.)*h)-1e-6))) if not LAY else int(round(FDT*U/LH))*arg('sub',1); dt=FDT/per
if LAY: assert abs(U*dt*arg('sub',1)-LH)<1e-6,(U*dt,LH)
print('GRID',n,'%.2f x %.2f m'%(n[0]*h,n[2]*h),'steps per frame',per,flush=True)
g.mk('burn',[('V',F3),('S',F3)],[('O','RGBA16F','WRITE'),('So','RGBA16F','WRITE'),('Do','R32F','WRITE')],'vec4 rx;vec4 ry;vec4 rz;vec4 t2;float dt;float h;float gas_;float swell;float cool;float U;float sink;float rise;float kick;float tm','''
void main(){ivec3 p=P3;vec4 v=texelFetch(V,p,0),q=texelFetch(S,p,0);vec3 a=(vec3(p)+.5-vec3(NN.xy*.5,0))*h;a.z-=HZ_;a.y-=HY_;
vec3 b=vec3(dot(rx.xyz,a),dot(ry.xyz,a),dot(rz.xyz,a)),half_=vec3(.0125,.025,.065);vec3 e=abs(b)-half_;float s=length(max(e,0.))+min(max(e.x,max(e.y,e.z)),0.);
float inside=smoothstep(.5*h,-.5*h,s),skin=smoothstep(1.8*h,.6*h,abs(s-.6*h));
// Held still: the pellet stops the air inside it.
v.z=mix(v.z,-U,inside);v.xy*=1.-inside;
// The skin burns unevenly, in patches that wander, and in time with the loop.
float n1=vn(b*60.+vec3(t2.xy*2.,0))*.6+vn(b*140.+vec3(0,t2.zw*3.))*.4;float m=skin*smoothstep(.2,.75,n1)*(1.+.3*t2.x*t2.w+.2*t2.z);
q=mix(q,vec4(max(q.x,.3),max(q.y,.9),max(q.z,FUEL),0),clamp(m,0.,1.)*min(1.,dt*4000.));
// Metal vapour burns as it meets air: heat, white smoke, swelling. Then the gas cools by its own glow.
float f=q.z*(1.-exp(-dt/TAU));q.z-=f;q.y=min(q.y+f*.75,1.15);q.x+=f*1.1;float T=q.y+.12;q.y=max(0.,q.y-dt*cool*T*T*T*T);
v.y+=dt*rise*q.y;
// Gusts in the burning gas, eddies of 5 to 25 cm carried along with it.
vec3 c=(a-vec3(0,0,U*.85*tm))*8.+40.;vec3 k1=vec3(vn(c),vn(c+vec3(31,7,3)),vn(c+vec3(5,57,19)))-.5,k2=vec3(vn(c*2.7),vn(c*2.7+vec3(3,17,43)),vn(c*2.7+vec3(25,5,91)))-.5;
v.xyz+=dt*kick*smoothstep(.05,.5,q.y)*smoothstep(-.05,.25,a.z)*(k1*2.+k2*1.4);
float D=gas_*m+swell*f/dt;q.x/=1.+dt*D;
// Clean, still air at the front; what swelled is let out at the back.
float z=float(p.z),in_=smoothstep(14.,4.,z);v*=1.-in_;q*=1.-in_;vec2 r=abs(vec2(p.xy)+.5-NN.xy*.5)/(NN.xy*.5);float w=smoothstep(.88,1.,max(r.x,r.y));v*=1.-w*min(1.,dt*U*8.);q*=1.-w*.3;
if(z>NN.z-9.)D-=sink;imageStore(O,p,v);imageStore(So,p,q);imageStore(Do,p,vec4(D));}'''.replace('HZ_','%.3f'%HZ).replace('HY_','(%.3f)'%HY).replace('TAU','%.5f'%arg('tau',.0035)).replace('FUEL','%.3f'%arg('fuel',1.3)))
g.mk('red',[('V',F3),('D',F3)],[('O','RGBA32F','WRITE')],'','''void main(){vec4 r=vec4(0);for(int k=0;k<512;k++){ivec3 p=P3*8+ivec3(k&7,(k>>3)&7,k>>6);if(float(p.z)<NN.z-9.)r.x+=texelFetch(D,p,0).x;r.y=max(r.y,length(texelFetch(V,p,0).xyz));}imageStore(O,P3,r);}''')
rn=tuple(x//8 for x in n); R=g.tex(rn,'RGBA32F')
if LAY:
    LN=int(round(32/LH)); LK=96; ls=(n[0],n[1],LN+LK); LV,LS=g.tex(ls,'RGBA16F'),g.tex(ls,'RGBA16F')
    g.mk('lay',[('V',F3),('S',F3)],[('A_','RGBA16F','WRITE'),('B_','RGBA16F','WRITE')],'int layer;int plane','void main(){if(P3.z>0)return;ivec3 p=ivec3(P3.xy,plane),q=ivec3(P3.xy,layer);imageStore(A_,q,texelFetch(V,p,0));imageStore(B_,q,texelFetch(S,p,0));}')
PLANE=n[2]-24; sink=[0.]
def rot(t):
    a=np.pi*t/LOOP*arg('turns',1)+.5; b=.45*np.sin(2*np.pi*t/LOOP+1)+.5   # half turns per loop: the pellet looks the same again
    ca,sa,cb,sb=np.cos(a),np.sin(a),np.cos(b),np.sin(b); return np.array([[1,0,0],[0,ca,sa],[0,-sa,ca]])@np.array([[cb,sb,0],[-sb,cb,0],[0,0,1]])
def scene(g,dt):
    M=[tuple(map(float,m))+(0.,) for m in rot(g.t)]; w=2*np.pi*g.t/LOOP; t2=tuple(map(float,(np.sin(3*w)*.6+np.sin(7*w+1)*.4,np.cos(2*w+2),np.sin(5*w+.5)*.6+np.sin(11*w)*.4,np.cos(4*w))))
    g.run('burn',V=g.V,S=g.S,O=('i',g.V1),So=('i',g.S1),Do=('i',g.D),rx=M[0],ry=M[1],rz=M[2],t2=t2,dt=dt,h=h,gas_=arg('gas',900.),swell=arg('swell',1.5),cool=arg('cool',50.),U=U,sink=float(sink[0]),rise=arg('rise',50.),kick=arg('kick',800.),tm=float(g.t+10.)); g.V,g.V1=g.V1,g.V; g.S,g.S1=g.S1,g.S
t0=time.time(); settle=int(np.ceil(arg('settle',1.5)*n[2]*h/U/FDT)); g.t=-settle*FDT; got=[]; k=0; layer=0; END=max(FR+K,int(np.ceil((LN+LK)*arg('sub',1)/per))+1 if LAY else 0)
def flux():
    g.run('red',rn,V=g.V,D=g.D,O=('i',R)); a=np.asarray(R.read(),'f4').reshape(-1,4); return a[:,0].sum(),a[:,1].max()
Z0=max(0,int((HZ-.25)/h))//2*2; HALF=arg('half',0)
def small(a): return a.reshape(a.shape[0]//2,2,a.shape[1]//2,2,a.shape[2]//2,2,2).mean((1,3,5)) if HALF else a.astype('f2')
f=-settle
while f<END:
    for _ in range(per):
        g.step(dt,scene,cycles=2); k+=1
        if LAY and f>=0 and layer<LN+LK and k%arg('sub',1)==0: g.run('lay',(n[0],n[1],1),V=g.V,S=g.S,A_=('i',LV),B_=('i',LS),layer=layer,plane=PLANE); layer+=1
    s,vm=flux(); sink[0]=.6*sink[0]+.4*s/(n[0]*n[1]*8.); f+=1
    if 0<=f<FR+K: got.append(small(g.get(g.S)[Z0:,:,:,:2]))
    if f%16==0: print('frame',f,'swells %.2f m3/s, fastest %.0f m/s, %.0f s'%(s*h**3,vm,time.time()-t0),flush=True)
a=np.stack(got).astype('f4'); print('nan',np.isnan(a).sum())
for i in range(K): w=(i+.5)/K; w=w*w*(3-2*w); a[i]=a[i]*w+a[FR+i]*(1-w)
a=a[:FR]; plane_h=h; h=h*(2 if HALF else 1); n=(a.shape[3],a.shape[2],n[2]); os.makedirs('E:/FlareCache/sim/raw',exist_ok=True); np.savez(f'E:/FlareCache/sim/raw/{NAME}.npz',d=a.astype('f2'),h=h,u=U,fdt=FDT,head=HZ-Z0*plane_h,heady=HY)
Zh=int(round((HZ-Z0*plane_h)/h))
for z in(0,.1,.2,.4,.6,.8,1.,1.25,1.5,1.75,2.,2.5):
    i=int(Zh+z/h)
    if i>=a.shape[1]-10: break
    one=a[:,i]; wid=lambda c,lv:np.mean([(o[...,c].max(0)>lv).sum()*h for o in one[::4]]); print('z %.2f heat max %.2f, mean-peak %.2f, wide at heat .3 %.2f, .6 %.2f m; soot peak %.2f, smoke wide %.2f'%(z,one[...,1].max(),a[:,i,...,1].mean(0).max(),wid(1,.3),wid(1,.6),one[...,0].max(),wid(0,.05)))
if LAY:
    h=plane_h; n=(ls[0],ls[1],n[2]); X=(np.arange(n[0])+.5-n[0]/2)*h
    def rd(t): return np.asarray(t.read(),'f4').reshape(ls[2],n[1],n[0],4)
    v,s=rd(LV),rd(LS); w=((np.arange(LK)+.5)/LK); w=(w*w*(3-2*w))[:,None,None,None]
    for q in(v,s): q[:LK]=q[:LK]*w+q[LN:]*(1-w)
    v,s=v[:LN],s[:LN]; v=np.stack([v[...,0],v[...,1],-v[...,2]],-1); m=s[...,0].sum(); r=np.sqrt((s[...,0].sum((0,1))*X**2).sum()/m)
    np.savez(f'E:/FlareCache/sim/raw/{NAME}_lay.npz',s=s[...,0].astype('f2'),q=s[...,1].astype('f2'),v=v.astype('f2'),h=h,hz=LH,age=(PLANE*h-HZ)/U); print('LAY spread %.3f m, forward speed %.1f m/s in the smoke, age %.3f'%(r,(v[...,2]*s[...,0]).sum()/m,(PLANE*h-HZ)/U))
print('SIM %.0f s'%(time.time()-t0))
