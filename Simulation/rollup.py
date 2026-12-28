# The air behind a wing: the sheet of swirl it sheds (elliptical lift) rolls up into two tip vortices and sinks.
# Vortex-blob simulation in the plane across the flight path; lengths in spans, circulation 1, so time is t*Gamma/span^2.
import numpy as np, gzip, struct, sys
N=420; th=(np.arange(N)+.5)/N*np.pi/2                       # crowded towards the tip
y=.5*np.sin(th); e=.5*np.sin(np.arange(N+1)/N*np.pi/2); z=np.zeros(N)
G=np.sqrt(np.maximum(1-(2*e)**2,0)); g=G[:-1]-G[1:]          # what each piece sheds; adds up to 1
C0=.022; NU=2.0e-5                                          # core (1.6 m at 75 m span), and its slow growth
def vel(py,pz,y,z,t):
    d2=C0*C0+4*NU*t; v=np.zeros(py.shape); w=np.zeros(py.shape)
    for s in (1,-1):
        a=py[...,None]-s*y; b=pz[...,None]-z; k=s*g/(2*np.pi*(a*a+b*b+d2)); v-=(k*b).sum(-1); w+=(k*a).sum(-1)
    return v,w
T=np.concatenate([[0],.01*2**(np.arange(20)/2)]); NY,NZ,YM,ZH=72,72,1.,.6
gy=np.linspace(0,YM,NY); gz=np.linspace(-ZH,ZH,NZ); out=[]; zc=[]; yc=[]; shapes=[]; t=0
for goal in T:
    while t<goal-1e-9:
        h=min(goal-t,.004+.012*min(t,1.5)); a=vel(y,z,y,z,t); b=vel(y+a[0]*h/2,z+a[1]*h/2,y+a[0]*h/2,z+a[1]*h/2,t); y=y+b[0]*h; z=z+b[1]*h; t+=h
    c=(g*z).sum(); zc.append(c); yc.append((g*y).sum()); shapes.append((y.copy(),z.copy()))
    P,Q=np.meshgrid(gy,gz+c); v,w=vel(P.reshape(-1),Q.reshape(-1),y,z,t); out.append(np.stack([v,w],-1).reshape(NZ,NY,2))
out=np.array(out); S=abs(out).max(); q=np.round(out/S*32767).astype('<i2')
raw=struct.pack('<4i3f',0x454B4157,len(T),NZ,NY,YM,ZH,S/32767)+T.astype('<f4').tobytes()+np.array(zc,'<f4').tobytes()+q.tobytes()
open('E:/FlareCache/wake/wake.gz','wb').write(gzip.compress(raw,9,mtime=0))
print('fastest',S,'size',len(gzip.compress(raw))//1024,'KB'); print('sink', [round(-a/max(b,1e-9),3) for a,b in zip(zc,T)][-6:], 'pair theory', 1/(2*np.pi*np.pi/4)); print('half distance',np.round(yc,3)[[0,8,-1]],'theory .393')
from PIL import Image, ImageDraw
im=Image.new('RGB',(1500,420),'black'); d=ImageDraw.Draw(im)
for k,i in enumerate((4,8,11,14,17)):
    Y,Z=shapes[i]
    for a,b in zip(Y,Z): x=k*300+20+a*420; Q=210-(b-zc[i])*420; d.ellipse([x-1,Q-1,x+1,Q+1],fill='white')
    d.text((k*300+20,5),f'tau {T[i]:.2f} = {T[i]*75*75/166:.1f} s Mercator',fill='white')
im.save('E:/FlareCache/wake/rollup.png')
