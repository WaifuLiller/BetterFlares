# A pop of sparks as a flare is shot out: grains of burning magnesium torn off it, in air that the plane has left rough.
# Axes: x sideways, y the way the flare is shot, z forwards; metres, in still air, the plane passing at 200 m/s. Writes pop.gz.
import numpy as np, gzip, struct, sys
BURSTS, SPARKS, SAMPLES, LONG = 4, 192, 40, .7
T = LONG*(np.arange(SAMPLES)/(SAMPLES-1))**1.7
def field(rng, n=26):       # swirling air without sources: sum of waves, each across its own direction; eddies of 0.5 to 5 m
    L = np.exp(rng.uniform(np.log(.5), np.log(5), n)); d = rng.normal(size=(n,3)); d /= np.linalg.norm(d,axis=1)[:,None]
    a = np.cross(d, rng.normal(size=(n,3))); a /= np.linalg.norm(a,axis=1)[:,None]; amp = L**(1/3); amp *= 14/np.sqrt((amp**2).sum()/2)
    k = d*(2*np.pi/L)[:,None]; w = amp/L*2.2; ph = rng.uniform(0,6.28,n)
    return lambda p,t: (np.sin(p@k.T+w*t+ph)*amp)@a
def burst(seed):
    rng = np.random.default_rng(seed); air = field(rng); out = []; queue = []
    clumps = rng.normal(size=(5,3))*[20,15,10]+[0,6,-10]; share = rng.dirichlet(np.ones(5)*.8)
    for i in range(96):
        scrap = rng.random() < .22; d = min(.27*np.exp(rng.normal(.45,.42)), 1.05); t0 = .022*rng.random()**1.6
        c = clumps[rng.choice(5,p=share)]; v = np.array([0,27,200.])+c+rng.normal(size=3)*[14,14,12]
        p = np.array([0,27,200.])*t0 + rng.normal(size=3)*.05
        queue.append(dict(p=p,v=v,t=t0,d=d,scrap=scrap,kid=0))
    dt = .0008
    while queue and len(out) < SPARKS:
        g = queue.pop(0); p,v,t,d0 = g['p'].copy(),g['v'].copy(),g['t'],g['d']; rho = 700 if g['scrap'] else 1580
        life = (.16+.3*rng.random())*(.6+d0*.5) if g['scrap'] else .52*d0*d0*rng.uniform(.85,1.2)+.02
        if g['kid']: life = g['life']
        brk = rng.uniform(.25,.6)*life if (not g['kid'] and not g['scrap'] and rng.random()<.16) else 9
        burstend = not g['kid'] and not g['scrap'] and d0>.42 and rng.random()<.42
        born = t; track = np.zeros((SAMPLES,4)); flick = rng.uniform(0,9); s = 0; hist = []
        while t-born < life+.07 and t < LONG:
            u = (t-born)/life; d = d0*np.sqrt(max(1-.93*min(u,1),.05)); r = v-air(p,t)*min(1,(t)*30); sp = np.linalg.norm(r)
            v = v - r*min(.75*.62*1.2/(rho*d*1e-3)*sp*dt,.5) + np.array([0,9.8*dt,0]); p = p+v*dt
            if g['scrap']: lum = .28*d0*max(1-u,0)**1.3
            else: lum = (d/.6)**2*(1 if u<1 else np.exp(-(u-1)*life/.012))*min((t-born)/.004+.3,1)
            f = .62+.38*np.sin(41*t*6.28+flick+3*np.sin(17*t*6.28+flick*2)); lum *= f*(1+.9*(rng.random()<.02))*(1+.5*min(sp/80,1))
            if g['kid']: lum *= .5
            hist.append((t,p.copy(),lum)); 
            if t-born > brk:
                brk = 9; kick = rng.normal(size=3)*7; v = v+kick; d0 *= .8
                for _ in range(rng.integers(1,3)): queue.append(dict(p=p.copy(),v=v-kick*rng.uniform(.8,1.8),t=t,d=d0*rng.uniform(.5,.8),scrap=False,kid=1,life=life*rng.uniform(.3,.6)))
            if burstend and u>=1:
                burstend = False; hist[-1] = (t,p.copy(),4.)
                for _ in range(rng.integers(4,8)): w = rng.normal(size=3); queue.append(dict(p=p.copy(),v=v+w/np.linalg.norm(w)*rng.uniform(14,34),t=t,d=.24,scrap=False,kid=2,life=rng.uniform(.025,.07)))
                break
            t += dt
        th = np.array([h[0] for h in hist]); ph = np.array([h[1] for h in hist]); lh = np.array([h[2] for h in hist])
        for a in range(3): track[:,a] = np.interp(T,th,ph[:,a])
        track[:,3] = np.interp(T,th,lh,left=0,right=0); out.append((born,th[-1],2. if g['kid'] else 1. if g['scrap'] else 0.,d0,track))
    while len(out)<SPARKS: out.append((9.,9.,0.,0.,np.zeros((SAMPLES,4))))
    main = sorted([o for o in out if o[2]<2],key=lambda o:-(o[1]-o[0])*o[3]); kids = [o for o in out if o[2]>=2]; return (main+kids)[:SPARKS]
B = [burst(s) for s in (3,11,24,37)]
with gzip.GzipFile('E:/FlareCache/pop/pop.gz','wb',9,mtime=0) as f:
    f.write(struct.pack('<4sIIIf',b'POPS',BURSTS,SPARKS,SAMPLES,LONG))
    f.write(np.array([[o[0],o[1],o[2],o[3]] for b in B for o in b],np.float32).tobytes())
    f.write(np.array([o[4] for b in B for o in b],np.float32).astype(np.float16).tobytes())
for b in B:
    P = np.array([o[4] for o in b]); on = lambda t: [i for i,o in enumerate(b) if o[0]<=t<=o[1]]
    for t in (.03,.08,.15,.25):
        j = np.argmin(abs(T-t)); q = P[on(t),j,:3]; print(f"{t:.2f}s alive {len(q)} spread {q.std(0).round(1)} middle {q.mean(0).round(1)}", end=' | ')
    print(sum(o[2]==2 for o in b),'kids', max(o[1] for o in b if o[1]<9).round(2) if 1 else '')
