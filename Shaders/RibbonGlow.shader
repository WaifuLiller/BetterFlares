// Glare around each burning head, its sparks, and the dark bits of wrapping at release. One draw call.
Shader "BetterFlares/RibbonGlow" {
 SubShader { Tags { "Queue"="Transparent+1" "RenderType"="Transparent" "IgnoreProjector"="True" }
 Pass { Blend One OneMinusSrcAlpha ZWrite Off ZTest Always Cull Off
 CGPROGRAM
 #pragma target 4.5
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 #include "RibbonCommon.cginc"
 uint _PerHead, _Sparks, _Crumbs; float _Pops[32];
 struct v2f { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; nointerpolation float4 col:TEXCOORD1; float3 ray:TEXCOORD2; nointerpolation float dist:TEXCOORD3; nointerpolation float deep:TEXCOORD4; };

 // A pop of sparks at the dispenser, as simulated (Simulation/pop_sim.py): grains of burning magnesium torn off the flare, braked and
 // swirled by the rough air behind the plane, shrinking as they burn; some break up, many end in a small burst of their own. Each is a
 // hot point smeared over a film's exposure, seen from the plane; the glow round it is left to the camera. The larger ones draw a thread of smoke.
 StructuredBuffer<float4> _PopInfo; StructuredBuffer<uint2> _PopTrack; float4 _PopSize; Texture3D _Smoke; SamplerState sampler_Smoke; float4 _BakeInfo;   // bursts, grains, moments, seconds
 float4 Track(uint g, float t) { float x=pow(saturate(t/_PopSize.w),1/1.7)*(_PopSize.z-1); uint i=min((uint)x,(uint)_PopSize.z-2), n=g*(uint)_PopSize.z+i; uint2 p=_PopTrack[n], q=_PopTrack[n+1];
  return lerp(f16tof32(uint4(p.x,p.x>>16,p.y,p.y>>16)),f16tof32(uint4(q.x,q.x>>16,q.y,q.y>>16)),x-i); }
 v2f Crumb(uint vid, uint iid) { v2f o; UNITY_INITIALIZE_OUTPUT(v2f,o); o.pos=float4(0,0,-1,1); Head h=_Heads[(uint)_Pops[iid/_Crumbs]]; uint k=iid%_Crumbs, grains=(uint)_PopSize.y; bool thread=k>=grains; uint piece=0; if (thread) { k-=grains; piece=k%8; k/=8; }
  uint g=min((uint)(Hash(h.seed*31)*_PopSize.x),(uint)_PopSize.x-1)*grains+k; float4 info=_PopInfo[g]; float t=h.age, own=h.seed*713+k*11.3; if (t<info.x || Hash(own)>lerp(.45,1,h.pop)) return o;
  float speed=length(h.plane)+1e-3; float3 ahead=h.plane/speed, down=h.thrown-h.plane; down=normalize(down-ahead*dot(down,ahead)+1e-4); float3 side=cross(down,ahead)*(Hash(h.seed*57)<.5?-1:1); float3x3 way=float3x3(side,down,ahead*min(speed/200,1.6)); float wide_=lerp(1.3,1.9,h.pop);
  uint c0=StripCorner(vid); float2 c=float2(c0&1,c0>>1)*2-1; float3 at=h.from+_Off, w=0;
  if (thread) { if (info.z>.5 || info.w<.36) return o; float from=info.x+.004, to=min(t,info.y); if (t>info.y+.45) return o; float u=(piece+(c.y*.5+.5))/8, s=lerp(to,from,(1-u)*(1-u)), e=.004; float3 p=at+mul(Track(g,s).xyz*float3(wide_,wide_,1),way), y=normalize(mul(Track(g,s+e).xyz-Track(g,max(s-e,0)).xyz,way)+ahead*1e-4);
   float old=t-s, glow=saturate(Track(g,s).w*1.5), dist=length(p), r=.022+.26*pow(max(old,0),.75), rs=max(r,.8*_PixelAngle*dist); w=p+normalize(cross(y,p))*c.x*rs; o.uv=float2(c.x,s*9+own); o.dist=dist;
   o.col=float4(.72*float3(.95,.97,1)*(1-.93*glow*exp(-old*22))*(_Sky*.8+_Ground*.2+_Sun*.4)+_FlareTint*h.power*.10/(dot(h.p+_Off-p,h.p+_Off-p)+2)+lerp(float3(1,.20,.01),float3(1,.46,.09),exp(-old*160))*7*glow*exp(-old*75),5+(min(.032/(r+.02),.6)*lerp(.15,1,pow(Hash(own+6),2))+2*glow*exp(-old*60))*sqrt(r/rs)*saturate(old*200+.3)*saturate((info.y+.45-t)*3.5)*saturate(u*8)*h.clear); }
  else { if (t>info.y) return o; float open=lerp(1/6000.,1/1500.,pow(Hash(own+5),2)); float4 now=Track(g,t), was=Track(g,max(t-open,info.x)); now.xy*=wide_; was.xy*=wide_; float lum=now.w; if (lum<.004) return o;
   float3 p=at+mul(now.xyz,way), y=mul(was.xyz-now.xyz,way)+h.plane*open; float dist=length(p); float3 z=p/dist; y-=z*dot(y,z); float len=length(y); y=len>1e-4?y/len:normalize(cross(float3(0,1,.001),z)); float3 x=cross(y,z);
   float big=saturate(lum*.8), r=lerp(.004,.013,sqrt(big)), rs=max(r,lerp(.7,1.5,big)*_PixelAngle*dist), l=len/rs, reach=lum>.35?14:3.5; float s=c.y>0?l+reach:-reach; o.uv=float2(c.x*reach,s); w=p+(x*c.x*reach+y*s)*rs; o.deep=l;
   float3 hue=info.z>1.5?float3(1,.50,.13):info.z>.5?float3(1,.30,.03):lerp(float3(1,.42,.09),float3(1,.70,.36),saturate(lum*1.1)); o.col=float4(hue*_SparkGain*9*pow(lum,.85)*h.clear*pow(r/rs,.8)/(1+.03*l),3); o.dist=dist; }
  o.ray=w; o.pos=mul(UNITY_MATRIX_VP,float4(w+_WorldSpaceCameraPos,1)); return o; }
 v2f vert(uint vid:SV_VertexID, uint iid:SV_InstanceID) { if (_PerHead==0) return Crumb(vid,iid); v2f o; UNITY_INITIALIZE_OUTPUT(v2f,o); Head h=_Heads[iid/_PerHead]; uint k=iid%_PerHead; vid=StripCorner(vid); float2 c=float2(vid&1,vid>>1)*2-1; float3 p=h.p+_Off; float3 w; o.uv=c; o.deep=.15; o.pos=float4(0,0,-1,1);
  if (k==0) { float dist=length(p); float3 z=p/dist, x=normalize(cross(float3(0,1,.001),z)), y=cross(z,x); float blaze=Blaze(h), far=saturate(14*_PixelAngle*dist/1.5), r=max(1.5,14*_PixelAngle*dist)*lerp(1,sqrt(max(blaze,.7)),far), s=1.5/r; w=p+(x*c.x+y*c.y)*r; o.deep=1.2; o.col=float4(_FlareTint*_GlowGain*h.heat*h.heat*h.clear*pow(s,1.3)*pow(blaze,lerp(.35,1.65,far))*lerp(.6,1,far),1); o.dist=dist; }
  else if (k==_PerHead-1) { // the flash at the dispenser, carried along by the plane
   if (h.launched<.5 || h.age>.07) return o; p=h.from+_Off+h.plane*h.age; float dist=length(p); float3 z=p/dist, x=normalize(cross(float3(0,1,.001),z)), y=cross(z,x); w=p+(x*c.x+y*c.y)*1.3; o.deep=1; o.col=float4(float3(1,.6,.25)*.5*_SparkGain*(1-h.age/.07)*h.clear,1); o.dist=dist; }
  else if (k<=_Sparks) { // a spark: thrown off, stopped by the air, falling behind; each one lives its own short life
   float id=h.seed*917+k*31.7, life=lerp(.12,.5,Hash(id)), gap=life*lerp(1.1,1.6,Hash(id+1)), t=_Clock/gap+Hash(id+2)*7, n=floor(t); float a=(t-n)*gap; id+=fmod(n,977)*13.7; float many=Hash(h.seed*77+.3); many*=many;
   if (a>life || a>h.age || k>many*_Sparks+(h.age<.4?6:0)) return o;
   float3 dir=normalize(float3(Hash(id+3),Hash(id+4),Hash(id+5))*2-1+1e-3); float drag=7; float3 v0=dir*lerp(2,9,Hash(id+6)); float g=(1-exp(-drag*a))/drag;
   float3 q=v0*g+h.axis*h.speed*(a-g)+float3(0,-4.9,0)*a*a; float3 v=v0*exp(-drag*a)+h.axis*h.speed*(1-exp(-drag*a)); float sp=length(v); p+=q; float dist=length(p);
   float r=.004, rs=sqrt(r*r+pow(.55*_PixelAngle*dist,2)); float3 y=v/max(sp,.01), x=normalize(cross(y,p)); w=p+x*c.x*rs*1.6+y*c.y*(rs+min(sp*.0025,.05)); o.col=float4(lerp(float3(1,.4,.08),float3(1,.17,0),a/life)*_SparkGain*h.heat*h.clear*saturate(1.2-a/life)*pow(r/rs,1.4),2); o.dist=dist; }
  else { // bits of case and wrapping, blown out with the flare, gone after half a second
   if (h.launched<.5 || h.age>.6) return o; float id=h.seed*517+k*17.3; float drag=lerp(5,14,Hash(id)); float3 dir=normalize(float3(Hash(id+3),Hash(id+4),Hash(id+5))*2-1+1e-3); float g=(1-exp(-drag*h.age))/drag; p=h.from+_Off+(h.thrown*lerp(.7,1,Hash(id+1))+dir*lerp(2,14,Hash(id+2)))*g+float3(0,-3,0)*h.age*h.age; float dist=length(p);
   float r=lerp(.012,.035,Hash(id+6)), rs=sqrt(r*r+pow(.5*_PixelAngle*dist,2)); float3 z=p/dist, x=normalize(cross(float3(0,1,.001),z)), y=cross(z,x); float ang=Hash(id+7)*6+h.age*lerp(-30,30,Hash(id+8)); float2 e=float2(cos(ang),sin(ang)); w=p+x*rs*(c.x*e.x-c.y*.6*e.y)+y*rs*(c.x*e.y+c.y*.6*e.x);
   o.col=float4(.08*(_Sky+_Ground+_Sun*.5), -saturate(r*r/(rs*rs))*saturate((.6-h.age)*5)); o.dist=dist; }
  o.ray=w; o.pos=mul(UNITY_MATRIX_VP,float4(w+_WorldSpaceCameraPos,1)); return o; }
 float4 frag(v2f i):SV_Target { float2 uv=ScreenAt(normalize(i.ray)); float back=SceneDepth(uv)/dot(normalize(i.ray),_CamFwd); float deep=i.col.a>2.5?.3:i.deep, seen=smoothstep(-.1*deep,deep,back-i.dist)*exp(-_HazeDensity*i.dist)*Through(uv,i.dist); float r2=dot(i.uv,i.uv);
  if (i.col.a<0) { float a=saturate(3-3*max(abs(i.uv.x),abs(i.uv.y)))*-i.col.a*seen; return float4(i.col.rgb*a,a); }
  if (i.col.a>4.5) { // its thread of smoke, a slice of the simulated smoke
   float2 q=clamp(float2(i.uv.x*.9,.12)/_BakeInfo.x,-.98,.98)*.5+.5; float d=_Smoke.SampleLevel(sampler_Smoke,float3(i.uv.y*.35,(2+q.x)/4,q.y/4),0).r; float a=saturate((i.col.a-5)*(1-i.uv.x*i.uv.x)*(d*2.2+.12))*seen; return float4(i.col.rgb*a,a); }
  if (i.col.a>2.5) { // a spark of the pop
   float along=clamp(i.uv.y,0,i.deep), y=i.uv.y-along, r3=i.uv.x*i.uv.x+y*y, u=along/max(i.deep,1e-3); float beat=lerp(1,.45+1.1*Hash(floor(u*7+i.col.g*91)+floor(i.col.r*37)),saturate(i.deep*.12)*.7);
   float core=exp(-r3*1.8)*beat*smoothstep(-.02,.25,min(u,1-u)+max(0,.3-i.deep*.05)), glare=r3<190?.009*(1-r3/190)*(1-r3/190)/(1+.06*r3):0;
   float3 c=i.col.rgb*core+i.col.r*float3(1,.40,.12)*glare; return float4(c*seen,saturate(core*i.col.r+glare*i.col.r*.45)*seen); }
  float a; if (i.col.a>1.5) a=exp(-i.uv.x*i.uv.x*4)*saturate(1-i.uv.y*i.uv.y); else { float e=saturate(1-r2); a=e*e*e*(.022/(r2+.022))*.65+e*e*e*e*.025; }
  return float4(i.col.rgb*a*seen,0); }
 ENDCG } } }
