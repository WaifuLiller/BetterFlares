# raw/{fast,slow,low}.npz -> out/flame.npz, averaged down to at most 192 x 64 x 64 cells
import numpy as np,os,sys; sys.path.insert(0,'E:/FlareCache/sim'); from scipy_free import resample_to,swap_in
o={}
for k in('fast','slow','mid','low'):
    k_=1.
    p=f'E:/FlareCache/sim/raw/{k}.npz'
    if not os.path.exists(p): continue
    z=np.load(p); d=z['d']; h=float(z['h']); nz,n=d.shape[1:3]; c=max(n*h/80,(nz-12)*h/240); NX=int(np.ceil(n*h/c/8)*8); NZ=min(240,int((nz-12)*h/c)//8*8)
    out=np.zeros((len(d),NZ,NX,NX,2),'f2')
    for i in range(len(d)):
        for j in(0,1): out[i,...,j]=resample_to(d[i,...,j].astype('f4'),h,c,c,NZ,NX,(0,0,(NZ*c-nz*h)/2))
    far=slice(int(NZ*.6),int(NZ*.92)); load=4.05*40/float(z['u']); k_=load/(out[:,far,...,0].astype('f4').sum((2,3)).mean()*c*c); out[...,0]*=k_
    o.update({'d_'+k:out,'cell_'+k:c,'dt_'+k:float(z['fdt']),'load_'+k:load,'speed_'+k:float(z['u']),'head_'+k:np.array([n*h*0,float(z['heady']),float(z['head'])])}); print(k,out.shape,'smoke x%.2f, peak %.0f /m'%(k_,out[...,0].max()),'cell %.4f'%c)
t='E:/FlareCache/out/flame.npz.part.npz'; np.savez(t,**o); swap_in(t,'E:/FlareCache/out/flame.npz')
