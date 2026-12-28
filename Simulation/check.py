import numpy as np
O='E:/FlareCache/out/'
for f in('trail','trail2','trail3'):
    z=np.load(O+f+'.npz'); d=z['d']; print(f,'age: width where opacity>.1 | optical depth through the middle 1/4 of the width | seam jump / usual step between slices | rise')
    for i in range(8):
        a=d[i].astype('f4'); h=float(z['cell_xy'][i]); t=a.sum(2)*h; w=((1-np.exp(-t))>.1).sum(1).mean()*h; Y=(np.arange(96)+.5-48)*h; m=np.abs(Y)<w/8; s=np.abs(a-np.roll(a,-1,0)).mean((1,2)); e=max(a[:,0].max(),a[:,-1].max(),a[:,:,0].max(),a[:,:,-1].max())
        print('%5.2f %.2f m | %.2f | %.2f | %.2f | nan %d edge %.3f'%(z['age'][i],w,t[:,m].mean(),s[-1]/s[:-1].mean(),z['offset_xy'][i,1],np.isnan(a).sum(),e))
z=np.load(O+'flame.npz')
for c in('fast','slow','mid','low'):
    q=z['d_'+c][...,1].astype('f4'); s=np.abs(q-np.roll(q,-1,0)).mean((1,2,3)); h=float(z['cell_'+c]); hz=float(z['head_'+c][2]); L=[]; W=[]
    for f in range(0,64,4): k=np.nonzero((q[f]>.55).any((1,2)))[0]; L.append((k[-1]-k[0]+1)*h); W.append(((q[f]>.55).any(2)).sum(1).max()*h)
    print(c,'loop jump / usual frame step %.2f, bright part %.2f +- %.2f m long, %.2f m wide, brightness flicker %.0f%%'%(s[-1]/s[:-1].mean(),np.mean(L),np.std(L),np.mean(W),100*np.std([(q[f]**5).sum() for f in range(64)])/np.mean([(q[f]**5).sum() for f in range(64)])))
