# -*- coding: utf-8 -*-
"""生成运控学习配图（v3）：三环框图 / 梯形vsS曲线 / PID与跟随误差"""
import os
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import FancyBboxPatch, FancyArrowPatch

plt.rcParams["font.sans-serif"] = ["Microsoft YaHei", "SimHei"]
plt.rcParams["axes.unicode_minus"] = False

OUT = r"D:\Projects\运控学习\assets"
os.makedirs(OUT, exist_ok=True)


def box(ax, x, y, w, h, text, fc="#EAF2FB", ec="#2C6FB5", fs=10.5):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0.02,rounding_size=0.05",
                                fc=fc, ec=ec, lw=1.4))
    ax.text(x + w / 2, y + h / 2, text, ha="center", va="center", fontsize=fs)


def sumbox(ax, x, y):
    ax.add_patch(plt.Circle((x, y), 0.16, fc="white", ec="#333", lw=1.2, zorder=5))
    ax.text(x, y, "+", fontsize=11, ha="center", va="center", zorder=6)
    ax.text(x - 0.3, y + 0.3, "−", fontsize=13, zorder=6)


def arrow(ax, p1, p2, color="#333333", ls="-", lw=1.3):
    ax.add_patch(FancyArrowPatch(p1, p2, arrowstyle="-|>", mutation_scale=13,
                                 lw=lw, color=color, linestyle=ls,
                                 shrinkA=0, shrinkB=0, zorder=4))


# ---------------- 图1：伺服三环串级结构 ----------------
fig, ax = plt.subplots(figsize=(13.2, 4.6))
ax.set_xlim(0, 14.6)
ax.set_ylim(0.55, 5.5)
ax.axis("off")
Y = 4.4

ax.text(0.15, Y, "位置指令", fontsize=10, va="center")
box(ax, 1.05, Y - 0.35, 1.0, 0.7, "x_ref")
arrow(ax, (2.05, Y), (2.79, Y))
sumbox(ax, 2.95, Y)
arrow(ax, (3.11, Y), (3.35, Y))
box(ax, 3.35, Y - 0.4, 1.45, 0.8, "位置环\nP + 前馈", fc="#FDECEA", ec="#C0392B")
arrow(ax, (4.8, Y), (5.34, Y))
sumbox(ax, 5.5, Y)
arrow(ax, (5.66, Y), (5.95, Y))
box(ax, 5.95, Y - 0.4, 1.4, 0.8, "速度环\nPI", fc="#FEF7E0", ec="#B7791F")
arrow(ax, (7.35, Y), (8.04, Y))
sumbox(ax, 8.2, Y)
arrow(ax, (8.36, Y), (8.6, Y))
box(ax, 8.6, Y - 0.4, 1.55, 0.8, "电流环\nPI + SVPWM", fc="#E8F8F5", ec="#1E8449")
arrow(ax, (10.15, Y), (10.55, Y))
box(ax, 10.55, Y - 0.45, 1.35, 0.9, "PMSM + 机械\n负载", fc="#EFEFEF", ec="#555")
arrow(ax, (11.9, Y), (12.25, Y))
box(ax, 12.25, Y - 0.4, 1.1, 0.8, "编码器", fc="#F4ECF7", ec="#7D3C98")
arrow(ax, (13.35, Y), (14.2, Y))
ax.text(14.25, Y + 0.28, "输出 θ", fontsize=10, va="center")

# 位置反馈
ax.plot([14.1, 14.1], [Y, 1.05], color="#C0392B", lw=1.4, zorder=2)
ax.plot([14.1, 2.95], [1.05, 1.05], color="#C0392B", lw=1.4, zorder=2)
arrow(ax, (2.95, 1.05), (2.95, Y - 0.18), color="#C0392B")
ax.text(6.2, 1.2, "位置反馈（全闭环 / 半闭环）", fontsize=9.5, color="#C0392B")

# 速度反馈（微分）
ax.plot([12.8, 12.8], [Y - 0.4, 2.0], color="#2C6FB5", lw=1.4, zorder=3)
ax.plot([12.8, 7.45], [2.0, 2.0], color="#2C6FB5", lw=1.4, zorder=3)
box(ax, 6.55, 1.75, 0.9, 0.5, "微分\ndθ/dt", fc="#EBF5FB", ec="#2C6FB5", fs=9)
ax.plot([6.55, 5.5], [2.0, 2.0], color="#2C6FB5", lw=1.4, zorder=3)
arrow(ax, (5.5, 2.0), (5.5, Y - 0.18), color="#2C6FB5")
ax.text(8.0, 2.14, "速度反馈 v（位置差分 / 观测器）", fontsize=9.5, color="#2C6FB5")

ax.text(3.75, Y - 0.72, "带宽 30~80 Hz", fontsize=9, color="#C0392B", ha="center")
ax.text(6.85, Y - 0.72, "带宽 200~500 Hz", fontsize=9, color="#B7791F", ha="center")
ax.text(9.4, Y - 0.72, "带宽 2~5 kHz", fontsize=9, color="#1E8449", ha="center")

ax.set_title("伺服三环（位置-速度-电流）串级结构 · 内环带宽须为外环的 4~10 倍", fontsize=14, pad=8)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "fig1_三环结构.png"), dpi=160)
plt.close(fig)


# ---------------- 图2：梯形 vs S 曲线 ----------------
def s_curve(vmax, amax, jmax, dist, dt=2e-4):
    for _ in range(120):
        tj = amax / jmax
        v_ramp = amax * tj
        if vmax < v_ramp:
            tj = np.sqrt(vmax / jmax)
            amax_eff = jmax * tj
            tva = 0.0
        else:
            amax_eff = amax
            tva = (vmax - v_ramp) / amax_eff
        d1 = jmax * tj ** 3 / 6
        d2 = (0.5 * jmax * tj ** 2) * tva + 0.5 * amax_eff * tva ** 2
        d3 = (0.5 * jmax * tj ** 2 + amax_eff * tva) * tj + amax_eff * tj ** 2 / 2 - jmax * tj ** 3 / 6
        d_acc = d1 + d2 + d3
        if 2 * d_acc > dist:
            vmax *= 0.985
            continue
        tcv = (dist - 2 * d_acc) / vmax
        break
    segs = [(tj, jmax), (tva, 0), (tj, -jmax), (tcv, 0), (tj, -jmax), (tva, 0), (tj, jmax)]
    tt, vv, aa, jj = [], [], [], []
    t0, v0, a0 = 0.0, 0.0, 0.0
    for dur, jk in segs:
        n = max(int(dur / dt), 2)
        ts = np.linspace(t0, t0 + dur, n)
        tau = ts - t0
        tt.append(ts)
        vv.append(v0 + a0 * tau + 0.5 * jk * tau ** 2)
        aa.append(a0 + jk * tau)
        jj.append(np.full_like(ts, jk))
        t0 += dur; v0 = vv[-1][-1]; a0 = aa[-1][-1]
    return (np.concatenate(tt), np.concatenate(vv), np.concatenate(aa),
            np.concatenate(jj), vmax, amax_eff)


vmax, amax, jmax, dist = 1.0, 2.0, 12.0, 1.9
ta = vmax / amax
tc = (dist - vmax * ta) / vmax
if tc < 0:
    ta = np.sqrt(dist / amax)
    vpk = amax * ta
    tc = 0
else:
    vpk = vmax
t = np.linspace(0, 2 * ta + tc, 1200)
v_t = np.piecewise(t, [t <= ta, (t > ta) & (t <= ta + tc), t > ta + tc],
                   [lambda x: amax * x, vpk, lambda x: vpk - amax * (x - ta - tc)])
a_t = np.piecewise(t, [t < ta, (t >= ta) & (t <= ta + tc), t > ta + tc],
                   [amax, 0, -amax])

tt, vv, aa, jj, vmax_s, amax_s = s_curve(vmax, amax, jmax, dist)

fig, axes = plt.subplots(3, 1, figsize=(10.6, 8.6), sharex=True)
axes[0].plot(t, v_t, lw=2.2, color="#C0392B", label="梯形（T 型）速度曲线")
axes[0].plot(tt, vv, lw=2.2, color="#2C6FB5", label="S 型速度曲线（限制加加速度）")
axes[0].set_ylabel("速度 v")
axes[0].legend(loc="lower right", fontsize=9.5)
axes[0].grid(alpha=.3)
axes[0].set_title("梯形 vs S 型：同样的 amax / vmax / 行程，S 型耗时更长但冲击更小", fontsize=12.5)

axes[1].plot(t, a_t, lw=2.2, color="#C0392B")
axes[1].plot(tt, aa, lw=2.2, color="#2C6FB5")
axes[1].axhline(amax, ls=":", color="#888")
axes[1].text(1.55, amax * 0.86, "amax 上限", fontsize=9, color="#777")
axes[1].set_ylabel("加速度 a")
axes[1].grid(alpha=.3)

axes[2].plot(t, np.zeros_like(t), lw=2.6, color="#C0392B",
             label="梯形：jerk 为冲击（瞬时无穷大，激励机械共振）")
axes[2].plot(tt, jj, lw=1.8, color="#2C6FB5", label="S 型：|jerk| ≤ jmax")
axes[2].set_ylabel("加加速度 j")
axes[2].set_xlabel("时间 t")
axes[2].set_ylim(-jmax * 1.45, jmax * 1.45)
axes[2].grid(alpha=.3)
axes[2].legend(loc="upper right", fontsize=9)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "fig2_梯形与S曲线.png"), dpi=160)
plt.close(fig)


# ---------------- 图3：PID 阶跃 + 跟随误差 ----------------
dt = 1e-4


def sim_2nd(kp, ki, kd, T=0.8, wn=25.0, zeta=0.25, Tf=0.004, wf=300.0):
    """二阶欠阻尼对象 + 反馈低通 + 微分低通（模拟真实伺服）"""
    y, v = 0.0, 0.0
    y_f, e_int, d_f = 0.0, 0.0, 0.0
    ys = []
    for _ in range(int(T / dt)):
        y_f += (y - y_f) * min(1.0, wf * dt)
        e = 1.0 - y_f
        e_int = np.clip(e_int + e * dt, -3.0, 3.0)      # 积分限幅（抗饱和）
        d_raw = -v                                         # 微分先行：只对反馈微分
        d_f += (d_raw - d_f) * min(1.0, dt / Tf)
        u = kp * e + ki * e_int + kd * d_f
        u = np.clip(u, -30, 30)
        acc = wn ** 2 * (u - y) - 2 * zeta * wn * v
        v += acc * dt
        y += v * dt
        ys.append(y)
    ys = np.array(ys)
    if np.max(np.abs(ys)) > 5:
        print(f"  [warn] 参数 kp={kp}, ki={ki}, kd={kd} 发散")
    return ys


fig, axes = plt.subplots(1, 2, figsize=(12.2, 4.4))
for (kp, ki, kd, lab, c) in [(2.0, 0, 0, "纯 P：有稳态误差", "#C0392B"),
                             (2.0, 12.0, 0, "PI：消除静差，但超调大、易振荡", "#B7791F"),
                             (2.0, 12.0, 0.06, "PID：同 ki 下超调显著减小", "#2C6FB5")]:
    ys = sim_2nd(kp, ki, kd)
    axes[0].plot(np.arange(len(ys)) * dt, ys, lw=1.8, label=lab, color=c)
axes[0].axhline(1, ls="--", color="#888", lw=1)
axes[0].set_ylim(-0.2, 1.55)
axes[0].set_title("阶跃响应（二阶欠阻尼对象，模拟柔性机械）", fontsize=12)
axes[0].set_xlabel("时间 t / s")
axes[0].set_ylabel("位置 y")
axes[0].legend(fontsize=9)
axes[0].grid(alpha=.3)

# 跟随误差：速度环闭环 ≈ tau*v' + v = u，位置是 v 的积分，故 Kv = Kp，e_ss = v / Kv
tau, kp = 0.05, 10.0
Kv = kp
t2 = np.arange(0, 1.2, dt)
v_cmd = 1.0
ref = v_cmd * t2
err = {}
for mode in ("p", "ff"):
    y, v = 0.0, 0.0
    out = []
    for i, r in enumerate(ref):
        e = r - y
        u = kp * e + (v_cmd if mode == "ff" else 0.0)   # 速度前馈：直接给等效速度指令
        v += dt * (u - v) / tau
        y += dt * v
        out.append(r - y)
    err[mode] = np.array(out)

axes[1].plot(t2, err["p"], lw=1.8, color="#C0392B",
             label=f"仅 P：e_ss ≈ v / Kv = {v_cmd:.1f} / {Kv:.0f} = {v_cmd/Kv:.2f}")
axes[1].plot(t2, err["ff"], lw=1.8, color="#2C6FB5", label="P + 速度前馈（Kvff = 1）：e ≈ 0")
axes[1].axhline(0, ls="--", color="#888", lw=1)
axes[1].set_title("匀速段的跟随误差：前馈才是精度关键", fontsize=12)
axes[1].set_xlabel("时间 t / s")
axes[1].set_ylabel("误差 e = ref − y")
axes[1].legend(fontsize=9)
axes[1].grid(alpha=.3)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "fig3_PID与前馈.png"), dpi=160)
plt.close(fig)

print("done:", sorted(os.listdir(OUT)))
print("e_ss 仅P =", err["p"][-1], " 前馈 =", err["ff"][-1])
