struct Head { float3 p; float power; float3 axis; float speed; float seed, age, heat, size; float3 from; float clear; float3 thrown; float pop; float3 plane; float launched; };
StructuredBuffer<Head> _Heads;
// A flare blazes up as it leaves the plane and settles within two seconds; the slow fade over its burn (heat) comes on top. The same in RibbonLook.cs.
float Blaze(Head h) { return h.launched>.5 ? .7+4.3*exp(-h.age/1.1) : 1; } uint _HeadCount;
float3 _World, _ToSun, _Sun, _Sky, _Ground, _Haze, _FlareTint; float _HazeDensity, _Clock, _Clouds, _CoreGain, _FlameGain, _GlowGain, _SparkGain;
// Everything is worked out from the camera that is drawing: the game's view and its target camera both show the flares.
#define _Off (_World - _WorldSpaceCameraPos)
#define _CamFwd (-UNITY_MATRIX_V[2].xyz)
#define _PixelAngle (2/(abs(UNITY_MATRIX_P[1][1])*_ScreenParams.y))
Texture2D _CameraDepthTexture;
// Where on the screen a direction lies, whatever the size the game renders at.
float2 ScreenAt(float3 rd) { float4 s=ComputeScreenPos(mul(UNITY_MATRIX_P,float4(mul((float3x3)UNITY_MATRIX_V,rd),1))); return s.xy/s.w; }
float SceneDepth(float2 uv) { uint w,h; _CameraDepthTexture.GetDimensions(w,h); if (w<64) return 1e6; return LinearEyeDepth(_CameraDepthTexture.Load(int3(min(uv*float2(w,h),float2(w-1,h-1)),0)).r); }
// How much of what is this far off shows through the game's volumetric clouds.
sampler3D _VC_CloudDepthTexture; float4 _VC_CloudDepthParams; float _VC_MaxDistance, _VC_RenderedCloudEnabled;
float Through(float2 uv, float far) {
 if (_VC_RenderedCloudEnabled < 0.5 || _Clouds < 0.5) return 1.0;
 float w = pow(saturate(far / max(_VC_MaxDistance, 1.0)), _VC_CloudDepthParams.w);
 float here = tex3Dlod(_VC_CloudDepthTexture, float4(uv, w, 0.0)).r, eye = tex3Dlod(_VC_CloudDepthTexture, float4(uv, 0.0, 0.0)).r;
 return saturate(eye > 0.5 ? here : exp(-max(here, 0.0))); }
float Hash(float n) { return frac(sin(n*12.9898+3.7)*43758.5453); }
uint StripCorner(uint vid) { uint t=vid/3, j=vid%3; if ((t&1) && j<2) j=1-j; return t+j; }   // a triangle strip drawn as single triangles
