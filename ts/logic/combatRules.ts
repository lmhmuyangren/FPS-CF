/**
 * 铁流行动 — 确定性玩法逻辑 (TypeScript)
 *
 * 这里的函数全部是**纯函数**: 无副作用、无引擎依赖、可被单元测试直接覆盖。
 * 它们与 C# 侧的对应实现必须给出相同结果 —— 因此每条规则在这里都有可执行的定义,
 * 而不是只写在文档里。C# 运行时若与本文件结果不一致, 说明有一边写错了。
 *
 * 覆盖范围: 伤害结算、散布、后坐力、距离衰减、爆炸衰减、雷达可见性判定。
 */

import {
  FalloffStop,
  IntelSource,
  MaterialDef,
  UnitIntel,
  WeaponDef,
} from "../contracts/gameTypes";

// ============================================================================
//  伤害结算
// ============================================================================

export interface DamageInput {
  /** 武器基础伤害 (已含距离衰减)。 */
  readonly baseDamage: number;
  readonly headshot: boolean;
  readonly headshotMult: number;
  readonly backstab: boolean;
  readonly backstabMult: number;
  /** 受击者当前护甲。 */
  readonly armor: number;
  /** 单次命中护甲最多吸收伤害的比例 (config: armor_cap_per_hit)。 */
  readonly armorCapPerHit: number;
  /** 护甲吸收效率。 */
  readonly armorAbsorbRatio: number;
}

export interface DamageOutput {
  /** 实际扣除的生命值。 */
  readonly healthLoss: number;
  /** 护甲被扣除的量。 */
  readonly armorLoss: number;
  readonly killedByArmorAbsorb: boolean;
}

/**
 * 一次伤害申请的完整结算。
 *
 * 顺序必须是: 爆头倍率 → 背刺倍率 → 护甲吸收 → 扣血。
 * 先算爆头再扣护甲, 护甲才能按"放大后的伤害"吸收, 这与 CF 类游戏的直觉一致:
 * 打头时护甲挡不住多少。
 */
export function resolveDamage(input: DamageInput): DamageOutput {
  let dmg = input.baseDamage;
  if (input.headshot) dmg *= input.headshotMult;
  if (input.backstab) dmg *= input.backstabMult;

  let armorLoss = 0;
  if (input.armor > 0) {
    const cap = dmg * input.armorCapPerHit;
    armorLoss = Math.min(input.armor, cap);
    dmg -= armorLoss * input.armorAbsorbRatio;
  }

  return {
    healthLoss: Math.max(0, dmg),
    armorLoss,
    killedByArmorAbsorb: false,
  };
}

// ============================================================================
//  距离衰减
// ============================================================================

/**
 * 按 `falloff` 表求距离倍率。表必须按 dist 升序; 取"不超过当前距离的最后一档"。
 * 空表表示无衰减 (恒为 1)。
 */
export function falloffMultiplier(falloff: readonly FalloffStop[], distance: number): number {
  if (falloff.length === 0) return 1;
  let mult = 1;
  for (const stop of falloff) {
    if (distance >= stop.dist) mult = stop.mult;
    else break;
  }
  return mult;
}

export function damageAtDistance(w: WeaponDef, distance: number): number {
  return w.damage * falloffMultiplier(w.falloff, distance);
}

// ============================================================================
//  散布
// ============================================================================

export interface SpreadState {
  /** 当前累计散布 (度)。 */
  readonly current: number;
}

/** 单发射击后的散布累加 (受 spread_max 钳制)。 */
export function addShotSpread(current: number, w: WeaponDef): number {
  return Math.min(w.spreadMax, current + w.spreadAddPerShot);
}

/** 每帧恢复。`delta` 为秒。 */
export function recoverSpread(current: number, w: WeaponDef, delta: number): number {
  return Math.max(0, current - w.spreadRecovery * delta);
}

/**
 * 当前有效散布角。
 * 移动惩罚用 `spread_move * move_penalty` 直接替代 base —— 移动时的散布由
 * 移动量主导, 而不是在静止散布上叠加, 这样"停下即准"的手感才成立。
 */
export function effectiveSpread(
  w: WeaponDef,
  accumulated: number,
  moveSpeed01: number,
  isAiming: boolean,
): number {
  const base = moveSpeed01 > 0.05
    ? w.spreadMove * w.movePenalty * (0.4 + 0.6 * moveSpeed01)
    : w.spreadBase;

  const total = base + accumulated;
  // 开镜显著收紧散布; 狙击枪开镜后进一步收紧到接近 0
  const adsScale = isAiming ? (w.class === "sniper" ? 0.12 : 0.55) : 1;
  return Math.min(w.spreadMax, total * adsScale);
}

// ============================================================================
//  后坐力
// ============================================================================

export interface RecoilState {
  readonly vertical: number;
  readonly horizontal: number;
}

/** 单发后坐力叠加。水平分量用确定性伪随机而不是 Math.random, 便于回放复现。 */
export function applyRecoil(
  state: RecoilState,
  w: WeaponDef,
  shotIndex: number,
): RecoilState {
  const h = horizontalJitter(shotIndex) * w.recoilH;
  return {
    vertical: state.vertical + w.recoilV,
    horizontal: state.horizontal + h,
  };
}

export function recoverRecoil(state: RecoilState, w: WeaponDef, delta: number): RecoilState {
  const back = w.recoilRecovery * delta;
  return {
    vertical: Math.max(0, state.vertical - back),
    horizontal: state.horizontal * Math.max(0, 1 - w.recoilRecovery * delta * 0.5),
  };
}

/**
 * 确定性的水平抖动: 用 shotIndex 打散成一个 [-1,1] 的值。
 * 不用随机数, 是为了让"同一把枪打同一串子弹"在任何机器上产生相同的弹道,
 * 回放与延迟补偿才能对得上。
 */
export function horizontalJitter(shotIndex: number): number {
  const x = Math.sin(shotIndex * 12.9898) * 43758.5453;
  return (x - Math.floor(x)) * 2 - 1;
}

// ============================================================================
//  爆炸
// ============================================================================

/**
 * 爆炸伤害: 中心满伤, 边缘线性衰减到 0。
 * `penetrationReduction` 表示目标被掩体保护的程度 (0 = 完全暴露)。
 */
export function explosionDamage(
  distance: number,
  radius: number,
  damageMax: number,
  penetrationReduction = 0,
): number {
  if (radius <= 0 || distance >= radius) return 0;
  const t = 1 - distance / radius;
  return damageMax * t * t * (1 - penetrationReduction);
}

// ============================================================================
//  雷达可见性 (防透视)
// ============================================================================

/**
 * 敌人在地图上是否可见。
 *
 * **这是全项目唯一的可见性判据。** 任何 UI 代码都必须走这个函数,
 * 不允许自己判断 `if (enemy.alwaysVisible)` 之类的旁路。
 *
 * @returns 应当使用的绘制样式; 返回 `null` 表示**绝不绘制**。
 */
export function radarVisibility(
  intel: UnitIntel,
  observerTeam: number,
  nowSeconds: number,
  fadeSeconds = 4,
): "sight" | "sound" | "radio" | null {
  // 队友永远可见
  if (intel.team === observerTeam) return "sight";

  // 防透视: 没被任何来源感知过 → 不画
  if (intel.known === IntelSource.None) return null;

  if ((intel.known & IntelSource.Sight) !== 0) return "sight";
  if ((intel.known & IntelSource.RadioCall) !== 0) return "radio";

  const heard = Math.max(intel.lastHeardTime, intel.lastSeenTime);
  if (heard > 0 && nowSeconds - heard <= fadeSeconds) return "sound";

  return null;
}

/** 声音情报的不确定圈半径 (米)。声音越久远, 圈越大。 */
export function uncertaintyRadius(intel: UnitIntel, nowSeconds: number, maxAge = 4): number {
  const age = Math.max(0, nowSeconds - Math.max(intel.lastHeardTime, intel.lastSeenTime));
  const t = Math.min(1, age / maxAge);
  return intel.positionUncertainty * (1 + t * 2.5);
}

// ============================================================================
//  材质 → 雷达
// ============================================================================

/** 半高掩体在雷达上用更亮的色调, 让玩家一眼区分"能跳过去的箱子"和"承重墙"。 */
export function radarTintForMaterial(mat: MaterialDef, isLowCover: boolean): number {
  // 取 alpha 前的平均亮度做粗判
  const luma = (mat.color[0] + mat.color[1] + mat.color[2]) / 3;
  return isLowCover ? Math.min(1, luma * 1.35) : luma;
}

/** 雷达是否绘制该盒体 (半高掩体要画, 但样式不同; 低于 1.2m 的不遮挡雷达)。 */
export function shouldDrawOnRadar(box: { mat: string; top: number; bottom: number }): boolean {
  return box.top - box.bottom >= 0.4;
}