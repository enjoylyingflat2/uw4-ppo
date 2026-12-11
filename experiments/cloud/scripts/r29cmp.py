"""Markdown table for R29 groups (seeds 1-32). usage: r29cmp.py"""
import json, statistics as st
R = "/mnt/project-files/ppo-experiments/results/"
groups = [("v10f 基準（正常資金）", json.load(open(R + "baseline_v10f_s1-32.json"))),
          ("A：v10f＋9,999 萬", [json.loads(l) for l in open(R + "r29_A_gold99m.jsonl")])]
for tag, name in [("r29_B1_19first", "B：先滅 #19（正常資金）"), ("r29_B1_19first_gold99m", "B：先滅 #19＋9,999 萬")]:
    try: groups.append((name, [json.loads(l) for l in open(R + tag + ".jsonl")]))
    except FileNotFoundError: pass
ks = ['Proof197Day','Proof196Day','Proof194Day','Proof193Day','Proof192Day','Proof198Day','Proof195Day']
def g(r, k):
    v = r.get(k); return v if isinstance(v, int) and v > 0 else None
print("| 組 | 局數 | 通關 | 最快（種子） | 通關中位 | " + " | ".join("#" + k[5:8] + " 中位（達標）" for k in ks) + " | GO | 回標題 | 步數上限 |")
print("|---|" + "---:|" * (7 + len(ks)))
for name, rs in groups:
    cl = [r for r in rs if r.get("Gate4Ok")]
    best = min(cl, key=lambda r: r["Days"]) if cl else None
    cells = [name, str(len(rs)), str(len(cl)), f"{best['Days']:,}（s{best['Seed']}）" if best else "-", f"{st.median([r['Days'] for r in cl]):,.1f}" if cl else "-"]
    for k in ks:
        v = [g(r, k) for r in rs if g(r, k)]
        cells.append(f"{st.median(v):,.0f}（{len(v)}）" if v else "-")
    cells += [str(sum(1 for r in rs if r.get("FailCode") == "GameOver")), str(sum(1 for r in rs if r.get("FailCode") == "ReturnedTitle")), str(sum(1 for r in rs if r.get("FailCode") == "MaxSteps"))]
    print("| " + " | ".join(cells) + " |")
