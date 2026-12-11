import json
D="D:/UW4_PPO_core/data"
st=json.load(open(f"{D}/ship_types.json",encoding="utf-8"))
def sp(s,w):
    Sq=lambda p:((7 if s[p]&2 else 0) if s[p]&1 else 0)+(3 if s[p]&4 else 0)
    Tri=lambda p:((0 if s[p]&2 else 8) if s[p]&1 else 0)+(4 if s[p]&8 else 0)
    F=max(0,Sq(1)*8-w); M=max(0,(Sq(0)+Sq(2))*5-w); Mz=max(0,Tri(1)*8-w); L=max(0,(Tri(0)+Tri(2))*6-w)
    return F,M,Mz,L
def base(F,M,Mz,L):
    sq=F+M; la=L+Mz
    return la//16+sq//8, la//24+sq//40
for t in st:
    if t["id"]>33: continue
    s=t["sail_config"]; w=t["hull_weight"]; masts=sum(1 for x in s if x&1)
    full=[x|12 if x&1 else x for x in s]
    b0=base(*sp(s,w)); b1=base(*sp(full,w))
    print(t["id"],t["name"],"sz",t["size_class_code"],"cfg",s,"masts",masts,"def base(ok,head)",b0,"full",b1,
          "K_full=base/(m+2)=%.2f/%.2f"%(b1[0]/(masts+2),b1[1]/(masts+2)) if masts else "")
