// Smoke trails and burning heads of all flares, one draw call. Every stretch of trail between two points of a flare's path
// is a box; the pixel shader follows the view ray through that stretch, cut off by the planes that it shares with its
// neighbours, so a trail has no seams, no doubled corners, and looks right from any side, also along its length.
Shader "BetterFlares/RibbonSmoke" {
 SubShader { Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
 Pass { Blend One OneMinusSrcAlpha ZWrite Off ZTest Always Cull Front
 CGPROGRAM
 #pragma target 4.5
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 #include "RibbonCommon.cginc"
 struct Seg { float3 p0; float b0; float3 p1; float b1; float3 n0; float s0; float3 n1; float s1; float3 a0; float m0; float3 a1; float m1; float seed, id, wide, spare; float4 torn; };
 StructuredBuffer<Seg> _Segs; StructuredBuffer<uint> _Order; int _First; StructuredBuffer<uint> _SlotToHead; struct SunIn { float2 sun; float left; float2 open; }; StructuredBuffer<SunIn> _SunIn;   // at both ends: sunlight; what other smoke leaves of the light

 Texture3D _Smoke, _Shade, _Flame; SamplerState sampler_Smoke, sampler_Shade, sampler_Flame;
 sampler2D _Wander;
 float4 _SmokeAge[16];          // two different pieces of trail: age, density scale, metres per repeat along the trail
 float4 _BakeInfo;              // half size of the tile in radii, shade scale, smoke per metre at the top of the flame's scale, metres per repeat along the trail
 float4 _FlameBox[4];           // at 150, 40, 22 and 8 m/s: length, half width, distance of the head from the start, seconds per loop
 float _SmokeGain, _Life, _Steps, _FlameWide, _FlameLong;
 struct v2f { float4 pos : SV_POSITION; float3 ray : TEXCOORD0;
  nointerpolation float3 P0 : A0; nointerpolation float3 P1 : A1; nointerpolation float3 N0 : A2; nointerpolation float3 N1 : A3; nointerpolation float3 U0 : A4; nointerpolation float3 U1 : A5;
  nointerpolation float4 ab : A6;     // birth, birth, arc, arc
  nointerpolation float4 mm : A7;     // smoke load at both ends, bound radius, seed
  nointerpolation float4 L0 : A8; nointerpolation float4 L1 : A9;   // light of the other flares at both ends: mean direction, strength
  nointerpolation float4 H : A10;     // own head: position, strength
  nointerpolation float4 K : A11;  // kind (0 smoke, 1 head), head index, widening of far heads, distance;  smoke: which piece of trail, width factor, where the flame's own smoke ends
  nointerpolation float4 soft : A13;  // how far torn smoke reaches past both ends, fading, while the next stretch takes over
  nointerpolation float4 sun : A12;   // how much sun gets through the other trails, at both ends; how torn the smoke is there
 };
 // Trails are cut into stretches by planes. Where torn smoke is wide and its trail bends, the planes cross inside it and the cuts would show: there
 // the stretches fade into each other instead. Both sides of a plane fade alike, so together they are always one whole.
 float Rise(float d, float e) { return smoothstep(-e,e,d); }
 float Radius(float age) { return .15 + .65*pow(max(age,1e-3), .68); }
 float Pace(float speed) { return speed>40 ? 1-saturate((speed-40)/110) : speed>22 ? 1+(40-speed)/18 : 2+saturate((22-speed)/14); }   // which two of the four flames
 float3 Box(float pace) { uint a=min((uint)pace,2); float3 b=lerp(_FlameBox[a].xyz,_FlameBox[a+1].xyz,pace-a); b.y*=_FlameWide; b.x=b.z+(b.x-b.z)*_FlameLong; return b; }
 float Soften(float r, float dist) { float p = .75*_PixelAngle*dist; return sqrt(r*r + p*p); }
 float3 Coarse(float s, float seed, float age, out float2 lump) {
  float4 w = tex2Dlod(_Wander, float4(s/2400 + seed*7.13, .75, 0, 0))*2 - 1; float4 v = tex2Dlod(_Wander, float4(s/600 + seed*3.77, .75, 0, 0))*2 - 1; lump = v.zw;
  return float3(w.x*6*saturate(age/14) + v.x*1.6*saturate(age/5), w.z*2.5*saturate(age/12) + v.y*1.2*saturate(age/5), w.y*6*saturate(age/14) + v.w*1.6*saturate(age/5)); }
 float4 Others(float3 p, uint own) { float3 dir = 0; float sum = 0;
  for (uint i=0; i<_HeadCount; i++) { Head h=_Heads[i]; float3 d=h.p+_Off-p; float e = (i==own ? 0 : h.power)/(dot(d,d)+1); sum+=e; dir+=normalize(d+1e-5)*e; } return float4(dir/max(sum,1e-9), sum/(1+sum/1.1)); }   // many flares together light the smoke no brighter than this
 v2f vert(uint vid : SV_VertexID, uint iid : SV_InstanceID) {
  static const uint strip[14] = {3,7,1,5,4,7,6,3,2,1,0,4,2,6};
  v2f o; UNITY_INITIALIZE_OUTPUT(v2f,o); uint c = strip[StripCorner(vid)], ref = _Order[iid + _First]; float r0, r1;
  if (ref & 0x80000000u) {      // a burning head
   uint hi = ref & 0x7fffffffu; Head h=_Heads[hi]; float pace=Pace(h.speed); float3 b=Box(pace);
   float3 p = h.p+_Off; float dist=length(p); float grow = h.size, more = Soften(b.y*grow, dist*1.8)-b.y*grow, wide=b.y*grow+more;
   o.N0=o.N1=h.axis; o.P0 = p - h.axis*(b.z*grow + more); o.P1 = p + h.axis*((b.x-b.z)*grow + more);
   o.U0=o.U1=normalize(cross(h.axis, abs(h.axis.y)<.9?float3(0,1,0):float3(1,0,0))); r0=r1=wide; o.ab=float4(0,0,b.y*grow,pace); o.mm=float4(h.heat,h.power,wide,h.seed); o.H=float4(p,h.power); o.K=float4(1,hi,wide/(b.y*grow),dist); o.sun.xy=_SunIn[hi].sun;
  } else {
   Seg g=_Segs[ref]; float2 age = max(_Clock - float2(g.b0,g.b1), 0); float2 l0,l1; float3 up=float3(0,1,0);
   o.P0 = g.p0+_Off+up*2.6*(1-exp(-age.x/1.7))+Coarse(g.s0,g.seed,age.x,l0); o.P1 = g.p1+_Off+up*2.6*(1-exp(-age.y/1.7))+Coarse(g.s1,g.seed,age.y,l1);
   // the bends turn the trail as well, or its stretches would not fit together
   float2 l2; o.N0=normalize(g.n0+(Coarse(g.s0+3,g.seed,age.x,l2)-Coarse(g.s0-3,g.seed,age.x,l2))/6); o.N1=normalize(g.n1+(Coarse(g.s1+3,g.seed,age.y,l2)-Coarse(g.s1-3,g.seed,age.y,l2))/6); SunIn sunIn=_SunIn[ref]; o.sun=float4(sunIn.sun,g.torn.xy); o.soft.zw=sunIn.open;
   o.U0=g.a0; o.U1=g.a1; o.soft.xy=.55*g.wide*g.torn.zw*saturate(g.torn.xy*5-.05)*float2(Radius(age.x),Radius(age.y))*(1+3.4*g.torn.xy);
   r0=Soften(Radius(age.x)*g.wide*(1+3.4*g.torn.x),length(o.P0)); r1=Soften(Radius(age.y)*g.wide*(1+3.4*g.torn.y),length(o.P1)); float3 cd=normalize(o.P1-o.P0+o.N0*1e-4); float sag=(length(o.N0-cd)+length(o.N1-cd))*length(o.P1-o.P0)*.16;
   float2 fine = .26*saturate(age/.5)+.65*saturate(age/2.2); float2 thin=float2(r0,r1); r0=r1=max(r0*1.47+fine.x, r1*1.47+fine.y)+sag+max(o.soft.x*length(o.N0-cd),o.soft.y*length(o.N1-cd));
   o.ab=float4(g.b0,g.b1,g.s0,g.s1);
   float2 load = float2(g.m0*(1+.5*l0.x*saturate(age.x)), g.m1*(1+.5*l1.x*saturate(age.y)))*_SmokeGain*sunIn.left*(1-smoothstep(_Life*.4,_Life,age))*lerp(1,1-smoothstep(_Life*.1,_Life*.6,age),g.torn.xy);   // torn smoke thins out sooner
   // in a big salvo, trails right at the camera would each fill the screen: thin them out there
   load*=lerp(1,smoothstep(1,3.5,float2(length(o.P0),length(o.P1))/(float2(Radius(age.x),Radius(age.y))*(1+3.4*g.torn.xy))),saturate((1-_Steps)/.6));
   // and of many torn trails, whose haze runs together anyway, a fifth stands in for all
   { float2 haze=saturate((1-_Steps)/.45)*smoothstep(.06,.28,g.torn.xy); load*=lerp(1,frac(g.seed*91.7)<.2?3.4:0,haze); } { float2 round=saturate((1-_Steps)/.6)*(1-smoothstep(25,80,float2(length(o.P0),length(o.P1))))*saturate((age-2)/3); load*=frac(g.seed*53.1)<.5?1-round:1+.9*round; } 
   o.mm=float4(load,r0,g.seed);
   float ends=1; uint own=_SlotToHead[(uint)g.id]; o.L0=Others(o.P0,own); o.L1=Others(o.P1,own); if (own<_HeadCount) { Head h=_Heads[own]; o.H=float4(h.p+_Off,h.power); float3 fb=Box(Pace(h.speed)); ends=(fb.x-fb.z)*h.size; }
   o.K=float4(0,frac(g.seed*37.7)<.5?0:8,g.wide,ends); if (max(load.x/(r0+.3),load.y/(r1+.3))<.004) { o.pos=float4(0,0,-1,1); return o; }
  }
  // a box around the stretch, turned towards the camera, whose ends lie in the shared planes
  float3 ax=normalize(o.P1-o.P0+o.N0*1e-4), mid=(o.P0+o.P1)*.5, e=cross(ax,mid); e = dot(e,e)>1e-4*dot(mid,mid) ? normalize(e) : normalize(o.U0-ax*dot(ax,o.U0));
  bool end=(c&4)!=0; float3 n=end?o.N1:o.N0, p=end?o.P1:o.P0; float3 a=normalize(e-n*dot(n,e)), b=cross(n,a); float r=(end?r1:r0)*1.04;
  if (max(o.soft.x,o.soft.y)>0) {   // a plain box that holds all of it, however the ends are turned
   n=ax; a=normalize(e-n*dot(n,e)); b=cross(n,a); r=max(r0,r1)*1.04; float slant=end?length(o.N1-ax):length(o.N0-ax); p+=ax*(end?1:-1)*((end?o.soft.y:o.soft.x)+r*min(slant,1)); }
  float3 w = p + a*((c&1)?r:-r) + b*((c&2)?r:-r); o.ray=w; o.pos=mul(UNITY_MATRIX_VP,float4(w+_WorldSpaceCameraPos,1)); return o; }
 float SlotOf(float age) { return age<.25 ? saturate(log2(age/.1+1e-6)/1.3219) : clamp(log2(age)+3,1,6.999); }
 float3 Uvw(uint k, float2 q, float along, float n) { q=clamp(q/_BakeInfo.x,-1+1/n,1-1/n)*.5+.5; return float3(along,((k&3)+q.x)/4,((k>>2)+q.y)/4); }
 float2 Turn(float2 q, float2 cs) { return float2(q.x*cs.x-q.y*cs.y, q.x*cs.y+q.y*cs.x); }
 float Phase(float c, float g) { float d=1+g*g-2*g*c; return (1-g*g)/(d*sqrt(d)); }
 float Depth(float3 sh, float2 dir, float along) { float s=max(sqrt(saturate(1-along*along)),.3); return max(sh.x+dot(sh.yz,dir/s),0)/s; }
 // The baked smoke as an endless cloud: folded over in two directions, repeating in the third.
 float Loose(float3 w, float4 A, uint k, float tex, out float2 along) { w.xz+=.4*sin(float2(w.y*.7+w.z*.5,w.x*.6-w.y*.5)); /* or the folds would show as mirror images */ float2 q=abs(frac(w.xz*.42)*2-1)*1.2-.6; along=w.yy*Radius(_SmokeAge[k].x)/max(_SmokeAge[k].z,.1); return _Smoke.SampleLevel(sampler_Smoke,Uvw(k,q,along.x,64),max(tex,0)).r; }
 // Torn smoke: big round puffs with clear gaps between them, their edges eaten into by smaller ones.
 float Puff(float3 w, float4 C, uint k, float tex, out float2 along) {
  float big=Loose(w*.17+7.3,C,k,tex-2.6,along), small=Loose(float3(w.x*.8+w.z*.6,w.y,w.z*.8-w.x*.6)*.5,C,k,tex-1,along);
  float c=big*1.25+small*.55-.37; return c<=0 ? 0 : c*c/(c+.10)*3.4; }
 float Puff2(float3 w, float4 C, uint k, float tex) { float2 al; return Puff(w,C,k,tex,al); }
 // Where a point of the view ray lies in the smoke: in the turned cross-section of the two baked ages that are blended, and along the trail.
 struct Spot { float4 q; float2 along; float age, load, R, wisp, torn; float3 n, u, v; float4 turn; };
 Spot Find(v2f i, float t, float3 p, uint k) {
  uint set=(uint)i.K.y; static const float turn[8]={2.4,2.2,1.8,1.4,.5,.5,.5,.5}; Spot o;
  float d0=dot(p-i.P0,i.N0), d1=dot(i.P1-p,i.N1), s=saturate(d0/max(d0+d1,1e-4)), s2=s*s, s3=s2*s, chord=length(i.P1-i.P0);
  float3 c=(2*s3-3*s2+1)*i.P0+(s3-2*s2+s)*chord*i.N0+(3*s2-2*s3)*i.P1+(s3-s2)*chord*i.N1;
  o.n=normalize(lerp(i.N0,i.N1,s)); float3 u=lerp(i.U0,i.U1,s); o.u=normalize(u-o.n*dot(o.n,u)); o.v=cross(o.n,o.u);
  o.age=max(_Clock-lerp(i.ab.x,i.ab.y,s),0); float arc=lerp(i.ab.z,i.ab.w,s); float torn=lerp(i.sun.z,i.sun.w,s); o.R=Soften(Radius(o.age)*i.K.z*(1+3.4*torn),t); o.torn=torn; o.wisp=saturate(torn+.75*smoothstep(.25,.8,o.age/_Life)); o.load=lerp(i.mm.x,i.mm.y,s);
  float4 w=tex2Dlod(_Wander,float4(arc/600+i.mm.w*5.31,.25,0,0))*2-1; float3 d=p-c; float2 q=(float2(dot(d,o.u),dot(d,o.v))-w.xy*.2*saturate(o.age/.5)-w.zw*.5*saturate(o.age/2.2))/o.R;
  o.along=arc/float2(_SmokeAge[k+set].z,_SmokeAge[k+set+1].z); float2 an=6.2832*i.mm.w+o.along*2.2+w.z*float2(turn[k],turn[k+1]); sincos(an.x,o.turn.y,o.turn.x); sincos(an.y,o.turn.w,o.turn.z);
  o.q=float4(Turn(q,o.turn.xy),Turn(q,o.turn.zw)); o.along+=i.mm.w*13.7; return o; }
 float4 March(v2f i, float3 rd, float t0, float t1, const bool TORN, const bool OWN) {
  float wide=i.K.z, tm=.5*(t0+t1); float slot=SlotOf(max(_Clock-.5*(i.ab.x+i.ab.y),0)); Spot m=Find(i,tm,rd*tm,min((uint)slot,6)); float tmFirst=tm; uint kFirst=min((uint)slot,6);
  if (max(i.soft.x,i.soft.y)<=0 || dot(i.N0,i.N1)>.93) { // tighter: the tube round the bent middle of this stretch, where the ray passes it
   float2 q=Turn(m.q.xy,float2(m.turn.x,-m.turn.y))*m.R; float3 c=rd*tm-m.u*q.x-m.v*q.y; float along=abs(dot(rd,m.n))*(t1-t0), r;
   r=min(m.R*1.45+min(along,2+2*m.R)*(.08+.12*m.R)+length(i.N0-i.N1)*(length(i.P1-i.P0)*.1+max(i.soft.x,i.soft.y)),i.mm.z*1.5);
   float3 d=rd-m.n*dot(rd,m.n), e=-c+m.n*dot(c,m.n); float A=dot(d,d), B=dot(d,e), C=dot(e,e)-r*r, D=B*B-A*C; if (A>1e-4) { if (D<=0) return 0; D=sqrt(D); t0=max(t0,(-B-D)/A); t1=min(t1,(-B+D)/A); if (t1<=t0) return 0; } }
   float len=t1-t0; bool blend=TORN&&max(i.soft.x,i.soft.y)>0; tm=.5*(t0+t1);
  // The ages that are blended are picked for the whole ray, by its middle; the blend itself runs on along the ray.
  float dA=dot(rd*tm-i.P0,i.N0), dB=dot(i.P1-rd*tm,i.N1); float ageM=max(_Clock-lerp(i.ab.x,i.ab.y,saturate(dA/max(dA+dB,1e-4))),0); uint k=min((uint)SlotOf(ageM),6);
  if (m.load*_Steps<.02 || m.load<.012*m.R) return 0; Spot a0=Find(i,t0,rd*t0,k), a1=Find(i,t1,rd*t1,k); float x0=.5;
  m=Find(i,tm,rd*tm,k);
  float pix=m.R/(_PixelAngle*tm+1e-5); float big=saturate(m.R/tm*3-.5)*saturate((1-_Steps)*3); // Steps lie at the same distances from the eye for all stretches, so that no edge shows where two of them meet.
  float few=lerp(1,_Steps,smoothstep(.005,.02,m.R/tm));   // a big salvo saves steps, but only on smoke that is large on the screen: thin trails would look like rope
  float ds=m.R/(clamp(pix*.3,2.5,lerp(6,3,saturate((1-few)*1.5)))*few*(1-.35*big)); if (m.torn>.05) ds*=lerp(1,lerp(1,2.3,saturate(m.torn*3-.4)),smoothstep(4,9,len/ds));   // soft: needs fewer steps
  ds=max(ds,len/20);
  // The steps lie in pairs. As they should get longer, the first of each pair grows until it has swallowed the second: then these are the first
  // steps of the next size. Without this the smoke would jump, and show an edge between two stretches, wherever the size changes.
  float lg=log2(ds), pair=exp2(floor(lg)+1), split=.5*(1+frac(lg)), first=floor(t0/pair); int N=2*((int)(floor(t1/pair)-first)+1);
  float invR=1/m.R;
  float tex=log2(max(_PixelAngle*tm,ds*.2)*invR/_BakeInfo.x*32); uint set=(uint)i.K.y; float4 A=_SmokeAge[k+set], B=_SmokeAge[k+set+1]; float3 L=0; float T=1;
  float3 toLight=normalize(_ToSun+float3(0,.45,0));
  // light that is the same along this short piece of the ray
  float csun=dot(rd,_ToSun), ph1=lerp(1,Phase(csun,.6),.45), ph2=lerp(1,Phase(csun,.3),.3); float3 alb=lerp(float3(.93,.92,.90),float3(.80,.74,.66),exp(-ageM/.5));
  float2 sun=float2(dot(_ToSun,m.u),dot(_ToSun,m.v)), up=float2(m.u.y,m.v.y); float sunA=dot(_ToSun,m.n); float share=saturate(dot(rd*tm-i.P0,m.n)/max(length(i.P1-i.P0),.01)), veil=lerp(i.sun.x,i.sun.y,share), open=lerp(.62,1,lerp(i.soft.z,i.soft.w,share)); float4 o4=lerp(i.L0,i.L1,saturate(dot(rd*tm-i.P0,m.n)/max(length(i.P1-i.P0),.01))); float3 other=normalize(o4.xyz+1e-4); float3 od=float3(dot(other,m.u),dot(other,m.v),dot(other,m.n));
  // The baked depth is read smoothly (its texels are as thick as the smoke is opaque); a second look at the smoke itself, a little
  // towards the light, gives the lumps their own shadows when they are near enough to be seen.
  float shl=max(tex-1,.6), near=saturate(pix/14-.4)*smoothstep(.45,.65,few)*(1-smoothstep(.3,.6,big))*(1-smoothstep(.1,.35,m.torn)); float2 sn=normalize(sun+.6*up+1e-4)*.16; float4 to2=float4(Turn(sn,m.turn.xy),Turn(sn,m.turn.zw));
  bool own=OWN&&i.H.w>0 && dot(rd*tm-i.H.xyz,rd*tm-i.H.xyz)<900+len*len;
  float kx=1/x0, ky=1/(1-x0);
  #define FIT(T_,F_) T_ F_##1,F_##2; { T_ da=(m.F_-a0.F_)*kx, db=a1.F_-a0.F_; F_##2=(db-da)*ky; F_##1=db-F_##2; }
  #define AT(F_) (a0.F_+x*(F_##1+x*F_##2))
  FIT(float4,q) FIT(float2,along) FIT(float,R) FIT(float,load) FIT(float,age) FIT(float,torn)
  float f0=SlotOf(a0.age)-k, fm=SlotOf(m.age)-k, f1=SlotOf(a1.age)-k; float fs2,fs1; { float da=(fm-f0)*kx, db=f1-f0; fs2=(db-da)*ky; fs1=db-fs2; }
  float cut=.34*m.wisp; float3 sumS=0; float sumD=0, sumW=0, sumX=0, sumP=0, backW=0, backX=0, backP=0;
  
  [loop] for (int j=0;j<N;j++) {
   float at=first+(j>>1), ta=max(t0,(at+((j&1)?split:0))*pair), tb=min(t1,(at+((j&1)?1:split))*pair), dt=tb-ta, tj=.5*(ta+tb), x=(tj-t0)/len; if (dt<=0) continue; float4 q=AT(q); if (min(dot(q.xy,q.xy),dot(q.zw,q.zw))>
 2.11
) continue;
     float2 al=AT(along); float R=AT(R), M=AT(load)/(R*R);
 float f=saturate(SlotOf(max(AT(age),0))-k);
   float part=1; [branch] if (blend) { float3 z=rd*tj; part=saturate(Rise(dot(z-i.P0,i.N0),i.soft.x+1e-3)+Rise(dot(i.P1-z,i.N1),i.soft.y+1e-3)-1); if (part<.004) continue; } float torn=AT(torn), drawn=TORN?smoothstep(.08,.45,torn):0, dens=0, puff=0; float2 loose=al; [branch] if (drawn<.99) dens=lerp(_Smoke.SampleLevel(sampler_Smoke,Uvw(k+set,q.xy,al.x,64),tex).r*A.y,_Smoke.SampleLevel(sampler_Smoke,Uvw(k+set+1,q.zw,al.y,64),tex).r*B.y,f);
   float rim=length(lerp(q.xy,Turn(Turn(q.zw,float2(m.turn.z,-m.turn.w)),m.turn.xy),f)); dens=max(dens-.5*smoothstep(.85,1.45,rim),0)*(1-smoothstep(1.05,1.45,rim)); [branch] if (m.wisp>.01) dens=max(dens-.34*m.wisp,0)*(1+.5*m.wisp);
   // Smoke torn by the air behind a plane has lost its trail's shape: a soft cloud, its wisps cut out of the simulated smoke as it lies in the air.
   [branch] if (drawn>.01) { float3 w=rd*tj-_Off; float2 fine; float4 C=_SmokeAge[4+set]; puff=Puff(w,C,4+set,tex,fine); loose=fine;   // always the same piece of cloud: changing it with age would make the smoke pop
    dens=lerp(dens,C.y*exp(-1.9*rim*rim)*(1-smoothstep(1.05,1.45,rim))*1.5*(puff+.012),drawn); } dens*=M*part; float3 p=rd*tj, h=i.H.xyz-p; float hh=dot(h,h);
   [branch] if (OWN&&i.H.w>0) dens*=smoothstep(.6*i.K.w,1.05*i.K.w,sqrt(hh)); if (dens*lerp(dt,ds,saturate(torn*4))<lerp(.002,.006,drawn)) continue;   // by the step, not by how short a piece of trail is
    
   float3 sh=_Shade.SampleLevel(sampler_Shade,Uvw(k+set,q.xy,al.x,32),shl).rgb, sb=_Shade.SampleLevel(sampler_Shade,Uvw(k+set+1,q.zw,al.y,32),shl).rgb;
   [branch] if (drawn>.01) { sh=lerp(sh,_Shade.SampleLevel(sampler_Shade,Uvw(k+set,q.xy,loose.x,32),shl).rgb,drawn); sb=lerp(sb,_Shade.SampleLevel(sampler_Shade,Uvw(k+set+1,q.zw,loose.y,32),shl).rgb,drawn); }
   sh.yz=Turn(sh.yz*2-1,float2(m.turn.x,-m.turn.y)); sb.yz=Turn(sb.yz*2-1,float2(m.turn.z,-m.turn.w)); sh=lerp(sh,sb,f)*_BakeInfo.y*M*R;
   [branch] if (near>0) { float d2=lerp(_Smoke.SampleLevel(sampler_Smoke,Uvw(k+set,q.xy+to2.xy,al.x,64),tex+.6).r*A.y,_Smoke.SampleLevel(sampler_Smoke,Uvw(k+set+1,q.zw+to2.zw,al.y,64),tex+.6).r*B.y,f)*M*R; sh.x+=near*.10*d2; }
   // the puffs shade each other and themselves: how much smoke lies a little way towards the light
   float dark=0; [branch] if (drawn>.01) { float2 no; float3 w=rd*tj-_Off; sh*=1-.75*drawn; dark=drawn*(.75*Puff2(w+toLight*2.2,_SmokeAge[4+set],4+set,tex+.5)+.2*puff); }
   float ts=Depth(sh,sun,sunA)+2.4*dark; float3 E=_Sun*veil*(.27*ph1*exp(-1.3*ts)+.35*ph2/(1+.5*ts));
   float tu=Depth(sh,up,m.n.y)+1.3*dark, td=max(2*sh.x-tu,0); E+=.55*open*(_Sky*(.15+.85/(1+.35*tu))+_Ground*(.15+.85/(1+.35*td)));
   [branch] if (o4.w>1e-4) { float to=Depth(sh,od.xy,od.z); E+=_FlareTint*o4.w*.45*(.35*exp(-to)+.5/(1+.35*to)); }
   [branch] if (own) { h*=rsqrt(hh+1e-6); float th=Depth(sh,float2(dot(h,m.u),dot(h,m.v)),dot(h,m.n)*.8); float ow=i.H.w/(hh+.5)*exp(-sqrt(hh)*.09); E+=_FlareTint*ow/(1+ow*.3)*(.35*exp(-th)+.5/(1+.35*th)); }
   float a=1-exp(-dens*dt); L+=T*a*alb*E; T*=1-a; if (T<.02) break; }
  return float4(L,1-T); }
 float3 Fire(float h) { float3 c=lerp(float3(1,.13,0),float3(1,.17,0),saturate((h-.3)/.22)); c=lerp(c,float3(1,.27,.01),saturate((h-.52)/.16)); c=lerp(c,float3(1,.40,.08),saturate((h-.68)/.24)); return lerp(c,float3(1,.80,.55),saturate((h-.92)/.13)); }
 float2 FlameAt(uint cas, float phase, float3 q) { float2 c=clamp(q.yz,-.94,.94)*.5+.5; float at=frac(phase)*32; uint a=((uint)at)&31, b=((a+1)&31)+cas*32; float f=frac(at); a+=cas*32;
  return lerp(_Flame.SampleLevel(sampler_Flame,float3(q.x,((a&3)+c.x)/4,((a>>2)+c.y)/32),0).rg, _Flame.SampleLevel(sampler_Flame,float3(q.x,((b&3)+c.x)/4,((b>>2)+c.y)/32),0).rg, f)*float2(_BakeInfo.z,1.2); }
 float4 Burn(v2f i, float3 rd, float t0, float t1, float back0) { float dither=frac(52.9829189*frac(dot(i.pos.xy,float2(.06711056,.00583715))));
  float blaze=Blaze(_Heads[(uint)i.K.y]), heat=i.mm.x, seed=i.mm.w, wf=i.K.z, hw=i.ab.z; float px=hw*wf/(_PixelAngle*i.K.w); int N=clamp((int)(px*.9),3,40); float ds=(t1-t0)/N;
  uint ca=min((uint)i.ab.w,2), cb=ca+1; float mix=i.ab.w-ca;
  float3 P=i.H.xyz, n=i.N0, u=i.U0, v=cross(n,u); float len0=dot(P-i.P0,n), len1=dot(i.P1-P,n); float pa=_Clock/_FlameBox[ca].w+seed*3.1, pb=_Clock/_FlameBox[cb].w+seed*3.1;
  float an=seed*40+_Clock*(2.7+3*frac(seed*9))*saturate(2.5-i.ab.w); float2 cs; sincos(an,cs.y,cs.x); float3 L=0; float T=1; float zero=lerp(_FlameBox[ca].z/_FlameBox[ca].x,_FlameBox[cb].z/_FlameBox[cb].x,mix);
  float3 lit=float3(.80,.74,.66)*(_Sun*i.sun.x*.2+_Sky*.24+_Ground*.15);
  [loop] for (int j=0;j<N;j++) { float3 p=rd*(t0+(j+dither)*ds)-P; float al=dot(p,n); float x = al<0 ? zero*(1+al/len0) : zero+(1-zero)*al/len1; float2 q=Turn(float2(dot(p,u),dot(p,v))/i.mm.z,cs);
   float2 g=0; if (mix<.99) g+=(1-mix)*FlameAt(ca,pa,float3(x,q)); if (mix>.01) g+=mix*FlameAt(cb,pb,float3(x,q));
   // glowing smoke: how bright follows from how hot, as a black body
   g.x*=1-smoothstep(.45,.95,al/len1); float hot=g.y*lerp(.6,1,heat), a=1-exp(-g.x*ds/wf); if (a<1e-4) continue; float e=exp(-24000*(1/(hot*2500+290)-1/2900.));
   L+=T*a*(Fire(hot)*e*_FlameGain*sqrt(blaze)+lit+_FlareTint*i.H.w*.06/(al*al+1)); T*=1-a; if (T<.01) break; }
  // the burning grain itself: a small ball of light, spread over at least a pixel
  float r=.06*sqrt(blaze), rs=Soften(r,i.K.w), Lc=(.12+.22*saturate(2-i.ab.w))*heat, rn=dot(rd,n), back=saturate((dot(P,rd)*rn-dot(P,n))/max(1-rn*rn,.05)/Lc); float3 m=P+n*back*Lc; float along=dot(m,rd); m-=rd*along;
  L+=float3(1,.80,.55)*_CoreGain*heat*heat*blaze*(1-.8*back)*exp(-dot(m,m)/(rs*rs))*(r/rs)*saturate((back0-along)*8+.5);
  return float4(L,1-T); }
 float4 frag(v2f i) : SV_Target {
  float3 rd=normalize(i.ray); float t0=.05, t1=1e6; 
 float2 uv=ScreenAt(rd);
 float back=SceneDepth(uv)/dot(rd,_CamFwd);
  // between the two shared planes
  float a0=dot(rd,i.N0), h0=dot(i.P0,i.N0)-i.soft.x, a1=dot(rd,i.N1), h1=dot(i.P1,i.N1)+i.soft.y;
  if (abs(a0)>1e-5) { if (a0>0) t0=max(t0,h0/a0); else t1=min(t1,h0/a0); } else if (h0>0) discard;
  if (abs(a1)>1e-5) { if (a1>0) t1=min(t1,h1/a1); else t0=max(t0,h1/a1); } else if (h1<0) discard;
  // and inside the tube around them
  float3 ax=normalize(i.P1-i.P0+i.N0*1e-4), m=-i.P0; float3 d=rd-ax*dot(rd,ax), e=m-ax*dot(m,ax); float A=dot(d,d), B=dot(d,e), C=dot(e,e)-i.mm.z*i.mm.z, D=B*B-A*C;
  if (A>1e-7) { if (D<=0) discard; D=sqrt(D); t0=max(t0,(-B-D)/A); t1=min(t1,(-B+D)/A); } else if (C>0) discard;
  t1=min(t1,back); if (t1<=t0) discard; float4 c; 
  [branch] if (i.K.x>.5) c=Burn(i,rd,t0,t1,back); else
 { [branch] if (max(i.sun.z,i.sun.w)>.08 || max(i.soft.x,i.soft.y)>0) c=March(i,rd,t0,t1,true,true); else { [branch] if (i.H.w>0) c=March(i,rd,t0,t1,false,true); else c=March(i,rd,t0,t1,false,false); } }
  float clear=exp(-_HazeDensity*t0); c.rgb=lerp(_Haze*c.a,c.rgb,clear); return c*Through(uv,t0); }
 ENDCG } } }
