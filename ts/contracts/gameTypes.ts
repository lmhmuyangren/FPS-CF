/**
 * 铁流行动 / IRONFLOW PROTOCOL — 数据契约 (TypeScript)
 *
 * 本文件是 data/*.yaml 的**类型化镜像**。C# 运行时通过同一批 YAML 文件读数据,
 * TS 侧负责在编译期锁死字段名与类型, 避免改表时改错字段却无人发现。
 *
 * 与 C# 的对应关系:
 *   WeaponDef        <-> src/Core/WeaponDef.cs
 *   RuntimeState     <-> src/Core/RuntimeState.cs
 *   MapData          <-> src/Core/MapData.cs
 */

/** 队伍。与 C# `IronFlow.Core.Team` 一一对应。 */
export enum Team {
  None = 0,
  Red = 1,
  Blue = 2,
}

/** 单位在地图层面的存活状态。 */
export enum UnitState {
  Alive = 0,
  Downed = 1,
  Dead = 2,
  Spectating = 3,
}

/**
 * 敌人被"发现"的来源 —— 防透视的核心。
 * `Known === IntelSource.None` 的敌人绝不会出现在小地图或大地图上。
 */
export const enum IntelSource {
  None = 0,
  Sight = 1 << 0,
  Footstep = 1 << 1,
  Gunshot = 1 << 2,
  HitTaken = 1 << 3,
  RadioCall = 1 << 4,
  BombBeep = 1 << 5,
}

export enum ObjectiveKind {
  None = 0,
  Planting = 1,
  Defusing = 2,
}

export type WeaponSlot = "primary" | "secondary" | "melee" | "throwable";
export type FireMode = "auto" | "semi" | "bolt";
export type WeaponClass =
  | "assault_rifle"
  | "battle_rifle"
  | "sniper"
  | "smg"
  | "pistol"
  | "revolver"
  | "blade"
  | "blunt"
  | "frag"
  | "smoke";

/** 距离衰减的一个节点。 */
export interface FalloffStop {
  readonly dist: number;
  readonly mult: number;
}

/** 一把武器的完整参数 (data/weapons.yaml 的一节)。 */
export interface WeaponDef {
  readonly id: string;
  readonly slot: WeaponSlot;
  readonly displayName: string;
  readonly class: WeaponClass;

  readonly damage: number;
  readonly rpm: number;
  readonly mag: number;
  readonly reserve: number;
  readonly maxReserve: number;
  readonly penetration: number;
  readonly headshotMult: number;
  readonly fireMode: FireMode;
  readonly boltTime: number;

  readonly recoilV: number;
  readonly recoilH: number;
  readonly recoilRecovery: number;

  readonly spreadBase: number;
  readonly spreadMove: number;
  readonly spreadAddPerShot: number;
  readonly spreadMax: number;
  readonly spreadRecovery: number;
  readonly movePenalty: number;

  readonly reloadTactical: number;
  readonly reloadEmpty: number;
  readonly adsTime: number;
  readonly deployTime: number;

  readonly tracerEvery: number;
  readonly muzzleFlashScale: number;
  readonly soundSet: string;
  readonly falloff: readonly FalloffStop[];

  // 近战
  readonly range: number;
  readonly swingTime: number;
  readonly cooldown: number;
  readonly backstabMult: number;

  // 投掷物
  readonly damageMin: number;
  readonly damageMax: number;
  readonly radius: number;
  readonly fuse: number;
  readonly count: number;
  readonly throwSpeed: number;
  readonly penaltyTeammate: number;
  readonly smokeDuration: number;
  readonly smokeGrowTime: number;
  readonly smokeFadeTime: number;
}

/** 俯视矩形 [x0, y0, x1, y1]。 */
export interface RectTuple {
  readonly rect: readonly [number, number, number, number];
}

export interface MapFloor extends RectTuple {
  readonly id: string;
  readonly mat: string;
  readonly top: number;
}

export type SlopeAxis = "none" | "east" | "west" | "north" | "south";

export interface MapBox extends RectTuple {
  readonly id: string;
  readonly mat: string;
  readonly bottom: number;
  readonly top: number;
  readonly slope?: SlopeAxis;
}

export type PoiKind =
  | "spawn_red"
  | "spawn_blue"
  | "site_a"
  | "site_b"
  | "choke"
  | "sniper_nest"
  | "mid"
  | "route";

export interface MapPoi extends RectTuple {
  readonly id: string;
  readonly kind: PoiKind;
  readonly label: string;
  readonly pos: readonly [number, number];
}

export interface NavNode {
  readonly id: string;
  readonly pos: readonly [number, number];
  readonly tag: readonly string[];
}

export interface PresetRoute {
  readonly id: string;
  readonly label: string;
  readonly points: readonly (readonly [number, number])[];
}

export interface MapData {
  readonly id: string;
  readonly displayName: string;
  readonly displayNameEn: string;
  readonly description: string;
  readonly supportedModes: readonly string[];
  readonly recommendedPlayers: readonly number[];
  readonly bounds: { readonly x0: number; readonly y0: number; readonly x1: number; readonly y1: number };
  readonly grid: { readonly cell: number };
  readonly floors: readonly MapFloor[];
  readonly walls: readonly MapBox[];
  readonly poi: readonly MapPoi[];
  readonly spawns: {
    readonly red: SpawnGroup;
    readonly blue: SpawnGroup;
  };
  readonly nav: readonly NavNode[];
  readonly presetRoutes: readonly PresetRoute[];
}

export interface SpawnGroup {
  readonly safe_rect: readonly [number, number, number, number];
  readonly points: readonly (readonly [number, number])[];
}

/** 材质在雷达上的表现 + 在 3D 世界里的表现 —— 同一份数据驱动两者。 */
export interface MaterialDef {
  readonly label: string;
  readonly kind: "floor" | "wall";
  readonly color: readonly [number, number, number, number];
  readonly colorEdge: readonly [number, number, number, number];
  readonly albedo: readonly [number, number, number, number];
  readonly height: number;
  readonly blocksBullet: boolean;
  readonly blocksSight: boolean;
  readonly destructible?: boolean;
  readonly hp?: number;
  readonly explodeOnDestroy?: boolean;
  readonly slope?: boolean;
  readonly penetrable?: boolean;
}

export interface PoiKindDef {
  readonly label: string;
  readonly short: string;
  readonly color: readonly [number, number, number, number];
  readonly icon: string;
  readonly bombSite?: boolean;
  readonly safeZone?: boolean;
}

/** 单个单位在地图层面的全部信息 (小地图/大地图共用)。 */
export interface UnitIntel {
  readonly id: number;
  name: string;
  team: Team;
  isLocal: boolean;
  isBot: boolean;
  slotNumber: number;

  posX: number;
  posY: number;
  posZ: number;
  yaw: number;
  pitch: number;

  state: UnitState;
  health01: number;
  armor01: number;

  /** 防透视门闩。 */
  known: IntelSource;
  lastSeenTime: number;
  lastHeardTime: number;
  positionUncertainty: number;

  carriesBomb: boolean;
  hasDroppedBombMarker: boolean;
  droppedBombX: number;
  droppedBombZ: number;

  performingObjective: boolean;
  objectiveProgress01: number;
  objectiveKind: ObjectiveKind;

  reloading: boolean;
  diedAt: number;
  lastShotYaw: number;
}

export interface BombIntel {
  present: boolean;
  planted: boolean;
  defused: boolean;
  exploded: boolean;
  carrierTeam: Team;
  carrierUnitId: number;
  siteId: string;
  plantX: number;
  plantZ: number;
  timeToExplode: number;
  defuseProgress01: number;
  beingDefused: boolean;
}

export type MatchModeId = "team_deathmatch" | "demolition";

export interface MatchRequest {
  readonly mapId: string;
  readonly modeId: MatchModeId;
  readonly playersPerTeam: number;
  readonly botPerTeam: number;
  readonly useNetwork: boolean;
  readonly simulatedLatencyMs: number;
}