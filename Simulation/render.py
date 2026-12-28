# Cycles pictures:  blender -b --factory-startup --python render.py -- what=flame|trail case=slow frame=0 age=3   (three views each)
import os,sys; sys.path.insert(0,os.environ['SMOKESIM'])   # folder with common.py
from common import *; import numpy as np, openvdb
s=fresh(); W=A.get('what','flame'); c=A.get('case','slow'); T='E:/FlareCache/sim/raw/'; night=arg('night',0)
def grid(nm,a,hx,hz,off):
    q=openvdb.FloatGrid(); q.copyFromArray(np.ascontiguousarray(a.transpose(2,1,0),dtype='f4'),tolerance=1e-4); q.name=nm; q.gridClass=openvdb.GridClass.FOG_VOLUME
    q.transform=openvdb.createLinearTransform([[0,-hx,0,0],[0,0,hx,0],[hz,0,0,0],[off[0],off[1],off[2],1]]); return q     # stream = world x, up = world z
if W=='flame':
    z=np.load('E:/FlareCache/out/flame.npz'); d=z['d_'+c][arg('frame',0)].astype('f4'); h=float(z['cell_'+c]); n=d.shape[1]; gs=[grid('density',d[...,0],h,h,(-float(z['head_'+c][2]),n*h/2,-n*h/2)),grid('heat',d[...,1],h,h,(-float(z['head_'+c][2]),n*h/2,-n*h/2))]; L=d.shape[0]*h; mid=(.55,0,-float(0)); views=dict(side=((mid[0],-4,0),mid,45),end=((-3.4,-.5,.3),(.3,0,0),45),angle=((-2.,-2.6,.9),(.45,0,0),45))
else:
    z=np.load('E:/FlareCache/out/%s.npz'%A.get('file','trail')); i=arg('age',3); d=z['d'][i].astype('f4')*arg('load',1.); hx=float(z['cell_xy'][i]); hz=float(z['cell_z']); n=96; gs=[grid('density',d,hx,hz,(-16,n*hx/2,-n*hx/2))]; w=n*hx; views=dict(side=((0,-26,1),(0,0,0),30),end=((-16-w*1.3,-w*.3,w*.12),(-6,0,0),30),angle=((-14,-13,6),(0,0,0),30))
f=T+'r_%s_%s.vdb'%(W,A.get('tag','0')); openvdb.write(f,grids=gs); bpy.ops.object.volume_import(filepath=f); o=bpy.context.object; o.location=(0,0,0)
m=bpy.data.materials.new('v'); m.use_nodes=True; t=m.node_tree; t.nodes.clear(); N=t.nodes.new; K=t.links.new; out=N('ShaderNodeOutputMaterial'); v=N('ShaderNodeVolumePrincipled'); K(v.outputs[0],out.inputs['Volume']); v.inputs['Density'].default_value=1.; v.inputs['Color'].default_value=(.9,.88,.85,1); v.inputs['Anisotropy'].default_value=.35
if W=='flame':
    # glow = extinction x blackbody of the smoke's own temperature
    a=N('ShaderNodeAttribute'); a.attribute_name='heat'; q=N('ShaderNodeAttribute'); q.attribute_name='density'
    def ma(op,x,y):
        k=N('ShaderNodeMath'); k.operation=op
        for i_,u in enumerate((x,y)):
            if isinstance(u,(int,float)): k.inputs[i_].default_value=u
            else: K(u,k.inputs[i_])
        return k.outputs[0]
    k=ma('ADD',ma('MULTIPLY',a.outputs['Fac'],2500.),290.); e=ma('MULTIPLY',ma('EXPONENT',ma('MULTIPLY',ma('SUBTRACT',ma('DIVIDE',1.,k),1/2900.),-24000.),0.),arg('glow',60.)); g=ma('MULTIPLY',e,q.outputs['Fac']); K(g,v.inputs['Emission Strength'])
    r=N('ShaderNodeValToRGB'); K(a.outputs['Fac'],r.inputs[0]); E=r.color_ramp.elements; E[0].position=.45; E[0].color=(1,.17,.005,1); E[1].position=1.; E[1].color=(1,.5,.16,1); x=E.new(.7); x.color=(1,.3,.03,1); K(r.outputs[0],v.inputs['Emission Color'])
o.data.materials.append(m)
import os
for nm,(cam,to,lens) in views.items():
    if s.camera: [bpy.data.objects.remove(x) for x in list(s.objects) if x.type in('CAMERA','LIGHT')]
    look(s,cam,to,lens,sun=(50,0,40),power=.02 if night else 4.,samples=arg('spp',64),res=(1100,520)); s.world.node_tree.nodes['Background'].inputs[1].default_value=.005 if night else .65; s.cycles.volume_bounces=4; s.cycles.max_bounces=8
    s.render.filepath=T+'cy_%s_%s_%s.png'%(W,A.get('tag','0'),nm); bpy.ops.render.render(write_still=True)
