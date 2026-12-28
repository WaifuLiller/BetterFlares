# Gas solver on the GPU for flares: everything wraps round (periodic) in x,y,z. Taken from SmokeSim/gas.py, with its two lessons built in:
# an overshooting MacCormack step REVERTS to the plain one, and one-cell ripples are filtered out of the velocity. Staggered grid, metres, seconds.
# V: speed relative to undisturbed air; the air itself streams along +z at U (0 for a trail lying in the air).
import gpu,numpy as np
HEAD='''
#define P3 ivec3(gl_GlobalInvocationID)
ivec3 wr(ivec3 p,ivec3 n){return ivec3(mod(vec3(p)+vec3(n)*4.,vec3(n))+.01);}
float h31(vec3 p){p=fract(p*.1031);p+=dot(p,p.zyx+31.32);return fract((p.x+p.y)*p.z);}
float vn(vec3 p){vec3 i=floor(p),f=fract(p);f=f*f*(3.-2.*f);return mix(mix(mix(h31(i),h31(i+vec3(1,0,0)),f.x),mix(h31(i+vec3(0,1,0)),h31(i+vec3(1,1,0)),f.x),f.y),mix(mix(h31(i+vec3(0,0,1)),h31(i+vec3(1,0,1)),f.x),mix(h31(i+vec3(0,1,1)),h31(i+vec3(1,1,1)),f.x),f.y),f.z);}
float fb(vec3 p){return vn(p)*.5+vn(p*2.03+7.)*.27+vn(p*4.1+3.)*.15+vn(p*8.3+11.)*.08;}
'''
VEL='''
vec3 vel(vec3 p){return vec3(texture(V,(p+vec3(.5,0,0))/NN).x,texture(V,(p+vec3(0,.5,0))/NN).y,texture(V,(p+vec3(0,0,.5))/NN).z+STREAM);}
vec3 back(vec3 p,float d){vec3 a=vel(p);return p-d*vel(p-.5*d*a);}
'''
F3='FLOAT_3D'
class Gas:
    def __init__(g,n,h,U=0.):
        g.n=n; g.h=h; g.U=U; g.t=0.; g.c={}
        g.V,g.V1,g.S,g.S1,g.A,g.B=[g.tex(n,'RGBA16F') for _ in range(6)]; g.D=g.tex(n,'R32F'); g.lv=[]; m=n
        while True:
            g.lv.append((m,g.tex(m,'R32F'),g.tex(m,'R32F')))
            if min(m)<=4 or any(x%2 for x in m): break
            m=tuple(x//2 for x in m)
        vel=VEL.replace('STREAM','%.4f'%U)
        g.mk('adv',[('V',F3),('Q',F3)],[('O','RGBA16F','WRITE')],'float d;int stag',vel+'''
void main(){vec3 c=vec3(P3)+.5;if(stag==0)imageStore(O,P3,texture(Q,back(c,d)/NN));
else{vec4 r=vec4(0);for(int a=0;a<3;a++){vec3 e=vec3(0);e[a]=.5;r[a]=texture(Q,(back(c-e,d)+e)/NN)[a];}imageStore(O,P3,r);}}''')
        g.mk('mac',[('V',F3),('Q',F3),('Q1',F3),('Q2',F3)],[('O','RGBA16F','WRITE')],'float d;int stag',vel+'''
void lim(vec3 q,out vec4 lo,out vec4 hi){ivec3 i=ivec3(floor(q-.5));lo=vec4(1e9);hi=-lo;for(int k=0;k<8;k++){vec4 s=texelFetch(Q,wr(i+ivec3(k&1,(k>>1)&1,k>>2),ivec3(NN)),0);lo=min(lo,s);hi=max(hi,s);}}
void main(){vec3 c=vec3(P3)+.5;vec4 b=texelFetch(Q1,P3,0),r=b+.5*(texelFetch(Q,P3,0)-texelFetch(Q2,P3,0)),lo,hi;
if(stag==0){lim(back(c,d),lo,hi);for(int a=0;a<4;a++)if(r[a]<lo[a]||r[a]>hi[a])r[a]=b[a];}
else for(int a=0;a<3;a++){vec3 e=vec3(0);e[a]=.5;lim(back(c-e,d)+e,lo,hi);if(r[a]<lo[a]||r[a]>hi[a])r[a]=b[a];}imageStore(O,P3,r);}''')
        g.mk('ripple',[('V',F3)],[('O','RGBA16F','WRITE')],'float k;float k2','''
vec4 f(ivec3 p){return texelFetch(V,wr(p,ivec3(NN)),0);}
void main(){vec4 c=f(P3),r=c;for(int a=0;a<3;a++){ivec3 e=ivec3(0);e[a]=1;r+=k/16.*(-f(P3-2*e)+4.*f(P3-e)-6.*c+4.*f(P3+e)-f(P3+2*e))+k2*(f(P3-e)-2.*c+f(P3+e));}imageStore(O,P3,r);}''')
        g.mk('div',[('V',F3),('D',F3)],[('R','R32F','WRITE')],'float h','''
void main(){ivec3 p=P3,m=ivec3(NN);vec3 a=texelFetch(V,p,0).xyz,b=vec3(texelFetch(V,wr(p+ivec3(1,0,0),m),0).x,texelFetch(V,wr(p+ivec3(0,1,0),m),0).y,texelFetch(V,wr(p+ivec3(0,0,1),m),0).z);imageStore(R,p,vec4(dot(b-a,vec3(1))-h*texelFetch(D,p,0).x));}''')
        g.mk('proj',[('V',F3),('P',F3)],[('O','RGBA16F','WRITE')],'','''
float pr(ivec3 p){return texelFetch(P,wr(p,ivec3(NN)),0).x;}
void main(){ivec3 p=P3;float c=pr(p);imageStore(O,p,vec4(texelFetch(V,p,0).xyz-vec3(c-pr(p-ivec3(1,0,0)),c-pr(p-ivec3(0,1,0)),c-pr(p-ivec3(0,0,1))),0));}''')
        NB='''
float at(ivec3 p){return imageLoad(P,wr(p,imageSize(P))).x;}
float sum(ivec3 p){return at(p+ivec3(1,0,0))+at(p-ivec3(1,0,0))+at(p+ivec3(0,1,0))+at(p-ivec3(0,1,0))+at(p+ivec3(0,0,1))+at(p-ivec3(0,0,1));}
'''
        g.mk('smooth',[('R',F3)],[('P','R32F','READ_WRITE')],'int odd',NB+'''void main(){ivec3 p=P3;p.x=p.x*2+((p.y+p.z+odd)&1);if(p.x>=imageSize(P).x)return;float c=imageLoad(P,p).x;imageStore(P,p,vec4(mix(c,(sum(p)-texelFetch(R,p,0).x)/6.,1.15)));}''')
        g.mk('down',[('R',F3)],[('P','R32F','READ_WRITE'),('O','R32F','WRITE'),('Z','R32F','WRITE')],'',NB+'''void main(){float r=0.;for(int k=0;k<8;k++){ivec3 p=P3*2+ivec3(k&1,(k>>1)&1,k>>2);r+=texelFetch(R,p,0).x-(sum(p)-6.*imageLoad(P,p).x);}imageStore(O,P3,vec4(r*.5));imageStore(Z,P3,vec4(0));}''')
        g.mk('up',[('C',F3)],[('P','R32F','READ_WRITE')],'','''void main(){vec3 s=vec3(imageSize(P));imageStore(P,P3,vec4(imageLoad(P,P3).x+texture(C,(vec3(P3)+.5)/s).x));}''')
    def tex(g,n,f,data=None):
        if data is not None:
            data=np.ascontiguousarray(data,dtype='f4').ravel(); t=gpu.types.GPUTexture(n,format=f,data=gpu.types.Buffer('FLOAT',data.size,data))
        else: t=gpu.types.GPUTexture(n,format=f); t.clear(format='FLOAT',value=(0.,)*(4 if 'RGBA' in f else 1))
        t.extend_mode('REPEAT'); t.filter_mode(True); return t
    def mk(g,name,samp,img,push,src):
        i=gpu.types.GPUShaderCreateInfo(); i.local_group_size(8,8,4); i.define('NN','vec3(%d.,%d.,%d.)'%g.n)
        for k,(a,t) in enumerate(samp): i.sampler(k,t,a)
        for k,(a,f,q) in enumerate(img): i.image(k,f,'FLOAT_3D',a,qualifiers={'READ','WRITE'} if q=='READ_WRITE' else {q})
        kinds={}
        for d in filter(None,push.split(';')): t,a=d.split(); i.push_constant({'float':'FLOAT','int':'INT','vec4':'VEC4','vec3':'VEC3'}[t],a); kinds[a]=t
        i.compute_source(HEAD+src); g.c[name]=(gpu.shader.create_from_info(i),kinds)
    def run(g,name,n=None,**k):
        s,kinds=g.c[name]; s.bind(); n=n or g.n
        for a,v in k.items():
            if isinstance(v,tuple) and len(v)==2 and v[0]=='i': s.image(a,v[1])
            elif isinstance(v,gpu.types.GPUTexture): s.uniform_sampler(a,v)
            elif kinds[a]=='int': s.uniform_int(a,v)
            else: s.uniform_float(a,v)
        gpu.compute.dispatch(s,-(-n[0]//8),-(-n[1]//8),-(-n[2]//4))
        if hasattr(gpu.state,'memory_barrier'): gpu.state.memory_barrier({'SHADER_IMAGE_ACCESS','TEXTURE_FETCH'})
    def cycle(g,l=0):
        n,P,R=g.lv[l]; half=(-(-n[0]//2),n[1],n[2])
        def sm(k):
            for _ in range(k):
                for o in(0,1): g.run('smooth',half,R=R,P=('i',P),odd=o)
        if l==len(g.lv)-1: sm(30); return
        sm(2); m,P2,R2=g.lv[l+1]; g.run('down',m,R=R,P=('i',P),O=('i',R2),Z=('i',P2)); g.cycle(l+1); g.run('up',n,C=P2,P=('i',P)); sm(2)
    def project(g,cycles=2):
        g.lv[0][1].clear(format='FLOAT',value=(0.,)); g.run('div',V=g.V,D=g.D,R=('i',g.lv[0][2]),h=g.h)
        for _ in range(cycles): g.cycle()
        g.run('proj',V=g.V,P=g.lv[0][1],O=('i',g.V1)); g.V,g.V1=g.V1,g.V
    def step(g,dt,extra,cycles=2,ripple=.25,soft=.25,mix=0.):
        d=dt/g.h; g.t+=dt
        for q,s in((g.S,0),(g.V,1)):
            g.run('adv',V=g.V,Q=q,O=('i',g.A),d=d,stag=s); g.run('adv',V=g.V,Q=g.A,O=('i',g.B),d=-d,stag=s); g.run('mac',V=g.V,Q=q,Q1=g.A,Q2=g.B,O=('i',g.V1 if s else g.S1),d=d,stag=s)
        g.S,g.S1=g.S1,g.S; g.V,g.V1=g.V1,g.V
        g.run('ripple',V=g.V,O=('i',g.V1),k=ripple,k2=0.); g.V,g.V1=g.V1,g.V
        if soft: g.run('ripple',V=g.S,O=('i',g.S1),k=soft,k2=mix*d); g.S,g.S1=g.S1,g.S
        extra(g,dt); g.project(cycles)
    def blocks(g):
        # Sums of smoke and heat (cells) and the fastest air, added up on the card in blocks of 8x8x8.
        if 'red8' not in g.c:
            g.mk('red8',[('V',F3),('S',F3)],[('O','RGBA32F','WRITE')],'','void main(){vec4 r=vec4(0);for(int k=0;k<512;k++){ivec3 p=P3*8+ivec3(k&7,(k>>3)&7,k>>6);r.xy+=texelFetch(S,p,0).xy;r.z=max(r.z,length(texelFetch(V,p,0).xyz));}imageStore(O,P3,r);}'); g.RD=g.tex(tuple(x//8 for x in g.n),'RGBA32F')
            g.mk('scale',[('S',F3)],[('O','RGBA16F','WRITE')],'float a;float b','void main(){imageStore(O,P3,max(texelFetch(S,P3,0),vec4(0))*vec4(a,b,1,1));}')
        g.run('red8',tuple(x//8 for x in g.n),V=g.V,S=g.S,O=('i',g.RD)); a=np.asarray(g.RD.read(),'f8').reshape(-1,4); return a[:,0].sum(),a[:,1].sum(),a[:,2].max()
    def get(g,t): return np.asarray(t.read(),dtype='f4').reshape(g.n[2],g.n[1],g.n[0],-1)
def save(path,**k):
    import os; t=path+'.part.npz'; np.savez(t,**k); os.replace(t,path)
