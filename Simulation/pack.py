# raw/*.npz -> out/trail.npz or out/puff.npz, centred, on grids that widen with age.   python pack.py trail|puff [rawname] [note]
import sys,glob,numpy as np; sys.path.insert(0,'E:/FlareCache/sim')
from scipy_free import resample_to,swap_in
import os
kind=sys.argv[1]; raw=sys.argv[2] if len(sys.argv)>2 else kind; F=sorted(glob.glob(f'E:/FlareCache/sim/raw/{raw}_[0-9][0-9].npz')); Z=[np.load(f) for f in F]; N=96; NZ=1024
age=np.array([float(z['age']) for z in Z]); st=[]
for z in Z:
    a=z['d'].astype('f4'); h=float(z['h']); m=a.sum(); nz,n,_=a.shape; X=(np.arange(n)+.5-n/2)*h; px,py=a.sum((0,1)),a.sum((0,2)); cx,cy=(px*X).sum()/m,(py*X).sum()/m; sx,sy=np.sqrt((px*(X-cx)**2).sum()/m),np.sqrt((py*(X-cy)**2).sum()/m)
    pz=a.sum((1,2)); T=(np.arange(nz)+.5-nz/2)*h; cz=(pz*T).sum()/m; sz=np.sqrt((pz*(T-cz)**2).sum()/m); st.append((cx,cy,cz,sx,sy,sz,m*h**3/(nz*h)))
st=np.array(st); smooth=lambda y,k:np.polyval(np.polyfit(np.log(age),y,k),np.log(age))
s=st[:,3:5].max(1) if kind=='trail' else st[:,3:6].max(1); W=np.minimum(21,np.exp(smooth(np.log(s),3))*(8.6 if kind=='trail' else 8.6)); out=[]
if kind=='puff': st[:,:3]=np.stack([smooth(st[:,i],5) for i in range(3)],1)
for i,z in enumerate(Z):
    a=z['d'].astype('f4'); h=float(z['h']); hx=W[i]/N
    out.append(resample_to(a,h,(L:=a.shape[0]*h)/NZ if kind=='trail' else hx,hx,NZ if kind=='trail' else N,N,st[i,:3] if kind=='puff' else (*st[i,:2],None)).astype('f2'))
d=np.stack(out); print(d.shape,'peak',d.reshape(len(d),-1).max(1)[::max(1,len(d)//8)],'width',W[::max(1,len(d)//8)].round(2),'kept',[round(float(d[i].astype('f8').sum()*(W[i]/N)**2*(32/NZ if kind=='trail' else W[i]/N)),3) for i in range(0,len(d),max(1,len(d)//8))])
def save(path,**k): t=path+'.part.npz'; np.savez(t,**k); swap_in(t,path)
if kind=='trail': save('E:/FlareCache/out/%s.npz'%raw,d=d,age=age,cell_xy=W/N,cell_z=32/NZ,offset_xy=st[:,:2],spread_xy=st[:,3:5],load=st[:,6])
else: save('E:/FlareCache/out/puff.npz',d=d,age=age,cell=W/N,offset_xyz=st[:,:3],spread_xyz=st[:,3:6])
