cd /e/FlareCache/sim; L=E:/FlareCache/sim/raw/slow_lay.npz; PY="D:/Steam/steamapps/common/Blender/5.3/python/bin/python.exe"
(bash run.sh trail_sim.py -- name=trail lay=$L seed=5 > trail.log; "$PY" pack.py trail trail >> trail.log) &
(bash run.sh trail_sim.py -- name=trail2 lay=$L seed=6 roll=11 > trail2.log; "$PY" pack.py trail trail2 >>trail2.log) &
(bash run.sh trail_sim.py -- name=trail3 lay=$L seed=7 roll=22 > trail3.log; "$PY" pack.py trail trail3 >>trail3.log) &
(bash run.sh trail_sim.py -- name=puff puff=1 lay=$L > puff.log; "$PY" pack.py puff >>puff.log) &
(bash run.sh flame_sim.py -- name=mid u=22 fdt=.01 h=.0065 nx=192 nz=384 half=1 heady=-.1 kick=450 rise=70 cool=35 > mid.log & bash run.sh flame_sim.py -- name=low u=8 fdt=.015 h=.0085 nx=192 nz=256 half=1 heady=-.42 kick=130 rise=75 cool=22 cfl=1.2 > low.log; wait; "$PY" pack_flame.py > packf.log 2>&1) &
wait; for k in flame trail puff; do "$PY" look.py $k; done > look.log 2>&1
