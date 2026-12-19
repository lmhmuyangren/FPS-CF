using Godot;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.UI
{
    /// <summary>一个武器槽位在 HUD 条带上的显示信息。</summary>
    public readonly struct WeaponSlotView
    {
        /// <summary>槽位号 1-4 (1 主武器 / 2 副武器 / 3 近战 / 4 投掷物)。</summary>
        public readonly int Slot;
        /// <summary>显示名 (枪名或类别名)。</summary>
        public readonly string Label;
        /// <summary>是否为当前激活槽位。</summary>
        public readonly bool Active;
        /// <summary>是否正在换弹 (只对手枪/步枪有意义)。</summary>
        public readonly bool Reloading;
        /// <summary>剩余弹药 (-1 = 不适用, 例如近战)。</summary>
        public readonly int Ammo;

        public WeaponSlotView(int slot, string label, bool active, bool reloading, int ammo)
        {
            Slot = slot;
            Label = label ?? "";
            Active = active;
            Reloading = reloading;
            Ammo = ammo;
        }
    }

    /// <summary>C4 / 目标物状态, 供 HUD 的中央状态条与进度条使用。</summary>
    public readonly struct BombStatusView
    {
        /// <summary>C4 是否在场 (有人携带或已放置)。</summary>
        public readonly bool Present;
        /// <summary>是否已放置。</summary>
        public readonly bool Planted;
        /// <summary>是否已被拆除。</summary>
        public readonly bool Defused;
        /// <summary>是否已爆炸。</summary>
        public readonly bool Exploded;
        /// <summary>包点 id ("A"/"B"/"")。</summary>
        public readonly string SiteId;
        /// <summary>放置后的引信倒计时 (秒)。未放置为负。</summary>
        public readonly float TimeToExplode;
        /// <summary>目标物操作进度 0..1 (下包或拆包)。</summary>
        public readonly float Progress01;
        /// <summary>true = 正在拆包 (进度条换成拆包配色)。</summary>
        public readonly bool Defusing;
        /// <summary>本地玩家是否持有 C4。</summary>
        public readonly bool CarriedByLocal;

        public BombStatusView(bool present, bool planted, bool defused, bool exploded,
            string siteId, float timeToExplode, float progress01, bool defusing, bool carriedByLocal)
        {
            Present = present;
            Planted = planted;
            Defused = defused;
            Exploded = exploded;
            SiteId = siteId ?? "";
            TimeToExplode = timeToExplode;
            Progress01 = progress01;
            Defusing = defusing;
            CarriedByLocal = carriedByLocal;
        }
    }

    /// <summary>
    /// 对局 HUD 根节点 —— 屏幕中央准星 + 四角信息 + 顶部比分条。
    ///
    /// <para>信息层级 (从最重要到最次要, 决定它们在屏幕上的位置与字号):</para>
    /// <list type="number">
    /// <item>准星 (中央, 随散布张开) + 命中标记 —— 唯一必须永远可见的东西</item>
    /// <item>右下: 弹药 mag/reserve —— 开火时视线本就在这附近</item>
    /// <item>左下: 生命 + 护甲 —— 受击时余光能扫到</item>
    /// <item>顶部中央: 比分 + 回合计时 + 阶段 —— 决策级信息, 不抢中央视线</item>
    /// <item>底部中央: C4 状态与下包/拆包进度 —— 爆破模式才出现</item>
    /// <item>右上: 击杀播报 (由 <see cref="KillFeed"/> 负责)</item>
    /// </list>
    ///
    /// <para><b>本类不拥有雷达/战术大地图</b>: 只通过 <see cref="AttachMapViews"/> 收下引用,
    /// 用来做"按 M 时把大地图显示出来"这一件事。地图本身怎么画是任务 C 的事。</para>
    ///
    /// <para>所有绘制都是即时模式 (_Draw), 不创建任何子节点、不加载任何素材,
    /// 因此这个类可以在任何场景里直接挂上去就跑。</para>
    /// </summary>
    public partial class HudRoot : Control
    {
        // ==================================================================
        //  状态 (全部由外部 setter 写入; HUD 自己不猜规则)
        // ==================================================================

        // ---- 准星 ----
        private float _spreadDeg;
        private float _hitmarkerTimer;
        private bool _hitmarkerHeadshot;
        private bool _hitmarkerKill;

        // ---- 生命 / 护甲 ----
        private float _health = 100f;
        private float _maxHealth = 100f;
        private float _armor = 100f;
        private float _maxArmor = 100f;

        // ---- 弹药 ----
        private int _magAmmo;
        private int _reserveAmmo;
        private int _magSize;
        private bool _reloading;

        // ---- 武器槽位条 ----
        private readonly List<WeaponSlotView> _slots = new();
        private int _activeSlot = 1;

        // ---- 顶部 ----
        private int _redScore;
        private int _blueScore;
        private float _timerSeconds = -1f;
        private string _phaseText = "";
        private string _modeLabel = "";

        // ---- C4 / 目标物 ----
        private BombStatusView _bomb;

        // ---- 死亡 / 复活 ----
        private float _respawnCountdown = -1f;

        // ---- 地图视图引用 (只读引用, 不管理其生命周期) ----
        private Node? _radarView;
        private Node? _tacticalMapView;
        private bool _mapExpanded;

        // ---- 时钟 ----
        private double _now;

        // ==================================================================
        //  生命周期
        // ==================================================================

        public override void _Ready()
        {
            // 铺满父节点并吃掉所有绘制区域
            SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            MouseFilter = Control.MouseFilterEnum.Ignore;

            // 生命/护甲上限优先取配置, 没配置就用 100 (与 player.max_health 默认一致)
            var cfg = IronFlow.Game.GameConfig.Current;
            if (cfg != null)
            {
                _maxHealth = cfg.Player.MaxHealth > 0f ? cfg.Player.MaxHealth : 100f;
                _maxArmor = cfg.Player.MaxArmor > 0f ? cfg.Player.MaxArmor : 100f;
                _health = _maxHealth;
                _armor = _maxArmor;
                _modeLabel = ModeLabel(cfg);
            }
            else
            {
                _modeLabel = "对局";
            }

            GD.Print("[HUD] HudRoot 就绪");
        }

        public override void _Process(double delta)
        {
            _now += delta;

            bool dirty = false;

            // 命中标记自动消失
            if (_hitmarkerTimer > 0f)
            {
                _hitmarkerTimer -= (float)delta;
                if (_hitmarkerTimer <= 0f) { _hitmarkerTimer = 0f; dirty = true; }
                else dirty = true;
            }

            if (dirty) QueueRedraw();
        }

        public override void _Draw()
        {
            Vector2 c = Size * 0.5f;

            DrawCrosshair(c);
            DrawHitmarker(c);
            DrawHealthArmor();
            DrawAmmo();
            DrawWeaponSlots();
            DrawTopScore();
            DrawBombStatus();
            DrawHints();
            DrawRespawnOverlay();
            DrawMatchResult(c);
        }

        /// <summary>
        /// 显示结算横幅 (§BH)。由装配层在 <c>MatchEndEvent</c> 到达时调。
        ///
        /// <para>之前这个事件零订阅方, 玩家看到的是"打着打着突然重载回主菜单"。
        /// 现在至少知道**谁赢了、为什么结束、比分多少**。</para>
        /// </summary>
        /// <param name="winner">胜方队伍。</param>
        /// <param name="reason">结束原因 (分数到 / 时间到 / 对方全灭 …)。</param>
        /// <param name="red">红队比分。</param>
        /// <param name="blue">蓝队比分。</param>
        /// <param name="localTeam">本地玩家所在队, 用来决定横幅配色与文案。</param>
        public void ShowMatchResult(Team winner, string reason, int red, int blue, Team localTeam)
        {
            _matchEnded = true;
            _resultReason = reason ?? "";
            _resultRedScore = red;
            _resultBlueScore = blue;

            bool draw = winner == Team.None;
            bool win = !draw && winner == localTeam;

            _resultHeadline = draw ? "平局" : (win ? "胜利" : "失败");
            _resultColor = draw ? HudTokens.Text
                          : (win ? HudTokens.HealthColor : HudTokens.HealthCritical);

            GD.Print($"[HUD] 结算横幅已显示: {_resultHeadline} " +
                     $"({red} : {blue}) —— {_resultReason}");
            QueueRedraw();
        }

        private bool _matchEnded;
        /// <summary>结算横幅标题 ("" = 未显示)。标量属性, 供 GDScript 测试读 (rematch 回归)。</summary>
        public string MatchResultHeadline => _resultHeadline;

        private string _resultHeadline = "";
        private string _resultReason = "";
        private int _resultRedScore;
        private int _resultBlueScore;
        private Color _resultColor = HudTokens.Text;

        /// <summary>
        /// 显示结算横幅: 谁赢了 / 为什么结束 / 比分。
        ///
        /// <para><b>为什么必须有这一条 (§BH)</b>:</para>
        /// <para><c>MatchEndEvent</c> 早就定义好了 (Winner / Reason / RedScore /
        /// BlueScore 四个字段都填对了), 而 <c>EventBus.MatchEnd</c>
        /// <b>零订阅方</b>。装配层收到 <c>OnMatchEnd</c> 之后只做两件事:
        /// 打一行 <c>GD.Print</c>、4 秒后 <c>ReloadCurrentScene()</c>。</para>
        ///
        /// <para>于是玩家的体验是: <b>打着打着画面突然重载回主菜单</b> ——
        /// 不知道谁赢了、不知道为什么结束、比分多少。
        /// 这是"整局体验的最后 4 秒什么都没有"。</para>
        ///
        /// <para>数据源用 <c>MatchEndEvent</c> 而不是另开一套: 那个结构体
        /// 字段是对的, 只是没人接。接上它比再造一个更省。</para>
        /// </summary>
        private void DrawMatchResult(Vector2 c)
        {
            if (!_matchEnded) return;

            // 半透明遮罩: 让结算压在战场之上, 但仍能看见后面的画面
            DrawRect(new Rect2(Vector2.Zero, Size), new Color(0f, 0f, 0f, 0.55f));

            float y = c.Y - 60f;

            string headline = _resultHeadline;
            Vector2 hs = HudTokens.Measure(this, headline, HudTokens.FontLarge);
            HudTokens.TextOutlined(this, headline,
                new Vector2(c.X - hs.X * 0.5f, y), _resultColor, HudTokens.FontLarge, 3);

            // 比分
            string score = _resultRedScore + "  :  " + _resultBlueScore;
            Vector2 ss = HudTokens.Measure(this, score, HudTokens.FontLarge);
            HudTokens.TextOutlined(this, score,
                new Vector2(c.X - ss.X * 0.5f, y + 52f), HudTokens.Text, HudTokens.FontLarge, 3);

            // 结束原因
            if (!string.IsNullOrEmpty(_resultReason))
            {
                Vector2 rs = HudTokens.Measure(this, _resultReason, HudTokens.FontBody);
                HudTokens.TextOutlined(this, _resultReason,
                    new Vector2(c.X - rs.X * 0.5f, y + 108f), HudTokens.TextDim, HudTokens.FontBody, 2);
            }
        }

        private static string ModeLabel(IronFlow.Game.GameConfig cfg)
        {
            // 模式名从配置里取不到 (它不属于 config_global.yaml), 这里用模式 id 的中文映射
            return "对局";
        }

        // ==================================================================
        //  对外 setter (HUD 的唯一输入口)
        // ==================================================================

        // ------------------------------------------------------------------
        //  只读快照 (供调试与冒烟测试读回)
        //
        //  HudRoot 是**纯被动视图**: 它不订阅任何事件, 血量/弹药/比分全靠宿主每帧喂。
        //  "喂没喂进去"光看画面上看不出来 (headless 也没画面), 所以暴露一组只读属性,
        //  让 tests/SmokeTest 能直接断言数值到位 —— 否则只能验证"没崩", 验证不了"生效"。
        // ------------------------------------------------------------------

        /// <summary>当前准星散布 (度)。</summary>
        public float SpreadDegNow => _spreadDeg;

        /// <summary>当前血量。</summary>
        public float HealthNow => _health;

        /// <summary>当前护甲。</summary>
        public float ArmorNow => _armor;

        /// <summary>当前弹匣 / 备弹。</summary>
        public int MagAmmoNow => _magAmmo;
        public int ReserveAmmoNow => _reserveAmmo;

        /// <summary>当前红蓝比分。</summary>
        public int ScoreRedNow => _redScore;
        public int ScoreBlueNow => _blueScore;

        /// <summary>命中标记剩余显示时间 (秒)。&gt; 0 表示刚打中人。</summary>
        public float HitmarkerRemaining => _hitmarkerTimer;

        /// <summary>复活倒计时剩余 (秒)。负数 = 活着, 不显示。</summary>
        public float RespawnCountdownNow => _respawnCountdown;

        /// <summary>
        /// 设置当前散布 (度)。准星四臂按它张开 —— 这是"枪准不准"最直接的反馈。
        /// </summary>
        public void SetSpread(float deg)
        {
            float v = float.IsNaN(deg) ? 0f : Math.Max(0f, deg);
            if (Math.Abs(v - _spreadDeg) < 0.01f) return;
            _spreadDeg = v;
            QueueRedraw();
        }

        /// <summary>
        /// 显示命中标记。三种形态视觉上必须可区分:
        /// 普通 = 白色四斜线; 爆头 = 金色四斜线 + 外圈; 击杀 = 红色放大 + 外圈。
        /// </summary>
        /// <param name="headshot">是否爆头。</param>
        /// <param name="kill">是否致死 (致死会盖掉爆头样式)。</param>
        public void ShowHitmarker(bool headshot, bool kill)
        {
            _hitmarkerHeadshot = headshot;
            _hitmarkerKill = kill;
            // 存活时间: 命中 0.18s, 爆头 0.26s, 击杀 0.45s —— 越长越"值得看一眼"
            _hitmarkerTimer = kill ? 0.45f : (headshot ? 0.26f : 0.18f);
            QueueRedraw();
        }

        /// <summary>设置弹药显示 (弹匣 / 备弹)。magSize 传 0 表示"不显示低弹药比例条"。</summary>
        /// <summary>
        /// 设置弹药。传入 **-1 表示"弹药不适用"** (近战 / 投掷物)。
        ///
        /// <para>为什么需要 -1: <c>WeaponDef</c> 的字段默认值是 <c>Mag = 30</c> /
        /// <c>MaxReserve = 120</c>, 而 weapons.yaml 的近战与投掷物段没有弹匣字段,
        /// 于是刀也能读出"30 / 120"。本类的注释早就写了"-1 = 不适用, 例如近战",
        /// 现在装配层真的会传 -1 过来了。</para>
        /// </summary>
        public void SetAmmo(int mag, int reserve)
        {
            if (mag == _magAmmo && reserve == _reserveAmmo) return;
            _magAmmo = mag;
            _reserveAmmo = reserve;
            // 弹匣容量: 没被显式设置过时用"本次见过的最大值"推断, 避免依赖武器表。
            // -1 (不适用) 不参与推断 —— 否则一次切到刀就会把 _magSize 污染成负数。
            if (mag > _magSize) _magSize = mag;
            QueueRedraw();
        }

        /// <summary>显式设置弹匣容量 (装配层知道武器表, 由它给准确值)。</summary>
        public void SetMagSize(int magSize)
        {
            if (magSize == _magSize) return;
            _magSize = magSize;
            QueueRedraw();
        }

        /// <summary>设置"正在换弹"状态 (弹药数字变灰 + 显示 RELOAD)。</summary>
        public void SetReloading(bool reloading)
        {
            if (reloading == _reloading) return;
            _reloading = reloading;
            QueueRedraw();
        }

        /// <summary>
        /// 设置"武器正在切出" (deploy_time 期间)。
        ///
        /// <para><b>为什么要单独一个状态</b>: 切枪后有 0.30~0.80 秒 (各枪不同)
        /// 武器不能开火, 这期间按 R / 左键都会被状态机**静默拒绝**。
        /// 玩家不知道是自己按错了还是游戏没收到 —— 竞技射击里这是硬伤。</para>
        ///
        /// <para><c>WeaponInstance.IsDeploying</c> 早就有了, 但 <c>src/UI/</c>
        /// 里**零读取** —— 也就是说这个状态从来没被显示过。</para>
        ///
        /// <para>表现: 切出期间准星变暗收窄, 让"现在打不了"这件事**看得见**
        /// (与换弹时弹药显示"--"是同一类信号)。</para>
        /// </summary>
        public void SetDeploying(bool deploying)
        {
            if (deploying == _deploying) return;
            _deploying = deploying;
            QueueRedraw();
        }

        private bool _deploying;

        /// <summary>设置生命与生命上限。</summary>
        public void SetHealth(float health, float maxHealth)
        {
            if (maxHealth > 0f) _maxHealth = maxHealth;
            float h = float.IsNaN(health) ? 0f : health;
            if (Math.Abs(h - _health) < 0.01f && Math.Abs(_maxHealth - maxHealth) < 0.01f) return;
            _health = Math.Max(0f, h);
            QueueRedraw();
        }

        /// <summary>设置护甲与护甲上限 (上限 0 = 本模式没有护甲, 不画护甲条)。</summary>
        public void SetArmor(float armor, float maxArmor)
        {
            _maxArmor = maxArmor;
            float a = float.IsNaN(armor) ? 0f : armor;
            if (Math.Abs(a - _armor) < 0.01f) return;
            _armor = Math.Max(0f, a);
            QueueRedraw();
        }

        /// <summary>设置顶部比分 (红 : 蓝)。</summary>
        public void SetScore(int red, int blue)
        {
            if (red == _redScore && blue == _blueScore) return;
            _redScore = red;
            _blueScore = blue;
            QueueRedraw();
        }

        /// <summary>设置顶部倒计时 (秒)。传负数表示"不计时", 只显示阶段文案。</summary>
        public void SetTimer(float seconds)
        {
            if (Math.Abs(seconds - _timerSeconds) < 0.05f) return;
            _timerSeconds = seconds;
            QueueRedraw();
        }

        /// <summary>设置阶段/比分文案 (模式写入 RuntimeState.MatchPhaseText 的那句)。</summary>
        public void SetPhaseText(string text)
        {
            if (text == _phaseText) return;
            _phaseText = text ?? "";
            QueueRedraw();
        }

        /// <summary>设置武器槽位条 (1 主 / 2 副 / 3 近战 / 4 投掷)。</summary>
        public void SetWeaponSlots(params WeaponSlotView[] slots)
        {
            if (slots == null) return;
            _slots.Clear();
            _slots.AddRange(slots);
            QueueRedraw();
        }

        /// <summary>设置当前激活槽位 (1-4)。槽位条高亮它。</summary>
        public void SetActiveSlot(int slot)
        {
            if (slot == _activeSlot) return;
            _activeSlot = slot;
            QueueRedraw();
        }

        /// <summary>设置复活倒计时 (秒)。传负数表示"活着, 不显示"。</summary>
        public void SetRespawnCountdown(float seconds)
        {
            if (Math.Abs(seconds - _respawnCountdown) < 0.05f) return;
            _respawnCountdown = seconds;
            QueueRedraw();
        }

        /// <summary>设置 C4 / 目标物状态 (中央进度条 + 右上 C4 徽标)。</summary>
        public void SetBombStatus(BombStatusView status)
        {
            _bomb = status;
            QueueRedraw();
        }

        /// <summary>设置模式标签 (顶栏左上角的小字)。</summary>
        public void SetModeLabel(string label)
        {
            if (label == _modeLabel) return;
            _modeLabel = label ?? "";
            QueueRedraw();
        }

        /// <summary>
        /// 收下雷达与战术大地图的引用。
        /// <para>HUD **不绘制也不管理**它们 —— 只用来在按 M 时切换大地图的可见性,
        /// 以及在大地图展开时把雷达淡出。地图内容完全由任务 C 的模块负责。</para>
        /// </summary>
        public void AttachMapViews(Node radar, Node tacticalMap)
        {
            _radarView = radar;
            _tacticalMapView = tacticalMap;
            ApplyMapVisibility();
            GD.Print($"[HUD] 地图视图已接入: 雷达 {(radar != null ? radar.Name.ToString() : "null")}, " +
                     $"大地图 {(tacticalMap != null ? tacticalMap.Name.ToString() : "null")}");
        }

        /// <summary>按 M 切换战术大地图 (project.godot 的 toggle_map)。</summary>
        public override void _UnhandledInput(InputEvent @event)
        {
            // 【用 InputMap 的动作匹配, 不要硬编码 Key.M (§BK)】
            //
            // 原来写的是 `k.Keycode == Key.M` —— 两个问题:
            //
            // 1. **绕过了 project.godot 的 toggle_map 映射**。那个动作早就定义了
            //    (physical_keycode: 77), 硬编码键码等于把它架空: 玩家改了键位
            //    这个功能不跟着变。
            // 2. **查的是 keycode, 而映射里存的是 physical_keycode** ——
            //    探针实测: 注入的事件里 `Keycode=None, PhysicalKeycode=M`。
            //    也就是说这两个字段**不一定都有值**, 查错一个就整条失效。
            //
            // 走 Input.IsActionJustPressedByEvent 两个问题都没有:
            // 键位以映射为准, 且 Godot 内部会同时比对 keycode 与 physical_keycode。
            // (GodotSharp 里没有 InputMap.ActionJustPressed —— 查 API 名请用
            //  tools/godot/GodotSharp/Api/Debug/GodotSharp.xml, 别凭印象写 (§AY)。)
            if (@event is InputEventKey && Input.IsActionJustPressedByEvent("toggle_map", @event))
            {
                _mapExpanded = !_mapExpanded;
                ApplyMapVisibility();
                GetViewport().SetInputAsHandled();
            }
        }

        /// <summary>大地图是否处于展开状态 (给地图模块/调试用)。</summary>
        public bool MapExpanded => _mapExpanded;

        private void ApplyMapVisibility()
        {
            // 雷达/大地图都是 Control (即 CanvasItem), 但引用以 Node 保存 ——
            // Visible 挂在 CanvasItem 上, 因此这里做安全转换。
            //
            // 【必须调 Toggle/Open/Close, 不能只改 Visible (§BB)】
            //
            // 原来这里只写 `tm.Visible = _mapExpanded`。而 TacticalMapView 的
            // 一切功能都挂在 `_open` 上:
            //     _Process 第一行:  if (!_open) return;      ← 时钟/拖拽/输入全停
            //     所有绘制入口也走 _open 分支
            // 而 `Toggle()` 在全仓库**零调用方** (只有 MainMenu 的设置面板有个
            // 同名方法, 是另一个类的)。
            //
            // 后果: 按 M 之后大地图**确实变可见了**, 但里面是空的一块 ——
            // 计时不走、拖不动、快捷键全废。玩家看到的是"按 M 弹出一张白板"。
            //
            // 这是 §AQ 那个形态的第三次: setter/属性**有调用方**、
            // 字段**有读点**, 两列都是绿的 —— 断的是第三列:
            // "链头有没有人真的去调那个该调的方法"。
            if (_mapExpanded)
            {
                if (_tacticalMapView is MapUI.TacticalMapView tmv) tmv.Open();
                else if (_tacticalMapView is CanvasItem tm2) tm2.Visible = true;

                if (_radarView is CanvasItem rv0) rv0.Visible = false;
            }
            else
            {
                if (_tacticalMapView is MapUI.TacticalMapView tmv2) tmv2.Close();
                else if (_tacticalMapView is CanvasItem tm1) tm1.Visible = false;

                if (_radarView is CanvasItem rv1) rv1.Visible = true;
            }
        }

        // ==================================================================
        //  绘制: 中央准星
        // ==================================================================

        private void DrawCrosshair(Vector2 c)
        {
            // 死亡时不画准星 —— 此时准星没有意义, 反而干扰观战/等待
            if (_respawnCountdown >= 0f) return;

            // 【切出期间准星收窄变暗】
            //
            // 切枪后 0.30~0.80 秒武器不能开火, 而这段时间原本**没有任何视觉反馈**
            // (WeaponInstance.IsDeploying 在 src/UI 里零读取)。
            // 玩家不知道"现在打不了"是因为还在切枪还是自己按错了。
            //
            // 做法: 收窄 + 变暗, 而不是隐藏 —— 隐藏会让人以为准星丢了。
            float gapMul = _deploying ? 0.45f : 1f;
            float alphaMul = _deploying ? 0.45f : 1f;

            // 散布 -> 像素偏移。系数 9 是"每度散布张开多少像素"的经验值:
            // 静止时散布约 0.5 度 -> 偏移 4.5px (紧凑); 扫射时 4 度 -> 36px (明显炸开)。
            float gap = (4f + _spreadDeg * 9f) * gapMul;
            float len = 7f;
            float thick = 2f;
            Color col = HudTokens.CrosshairColor * new Color(1f, 1f, 1f, alphaMul);

            // 四臂 (上/下/左/右)
            DrawRectThick(c + new Vector2(-thick * 0.5f, -gap - len), new Vector2(thick, len), col);
            DrawRectThick(c + new Vector2(-thick * 0.5f, gap), new Vector2(thick, len), col);
            DrawRectThick(c + new Vector2(-gap - len, -thick * 0.5f), new Vector2(len, thick), col);
            DrawRectThick(c + new Vector2(gap, -thick * 0.5f), new Vector2(len, thick), col);

            // 中心点: 散布小的时候给一个精确点, 大了就淡出 (避免和四臂糊在一起)
            float dotAlpha = Math.Clamp(1f - _spreadDeg / 4f, 0f, 1f) * 0.9f * alphaMul;
            if (dotAlpha > 0.02f)
                DrawCircleCentered(c, 1.4f, new Color(col, dotAlpha));
        }

        // ==================================================================
        //  绘制: 命中标记
        // ==================================================================

        private void DrawHitmarker(Vector2 c)
        {
            if (_hitmarkerTimer <= 0f) return;

            float life = _hitmarkerKill ? 0.45f : (_hitmarkerHeadshot ? 0.26f : 0.18f);
            float t = Math.Clamp(_hitmarkerTimer / life, 0f, 1f);
            Color col = _hitmarkerKill ? HudTokens.KillColor
                       : (_hitmarkerHeadshot ? HudTokens.HeadshotColor
                       : HudTokens.HitmarkerColor);
            col = new Color(col, col.A * t);

            // 击杀比命中的斜线更长更粗, 一眼能分辨
            float inner = _hitmarkerKill ? 7f : (_hitmarkerHeadshot ? 6f : 5f);
            float outer = inner + (_hitmarkerKill ? 9f : 7f);
            float thick = _hitmarkerKill ? 2.6f : 2f;

            DrawDiagonalTick(c, inner, outer, thick, col, 1, 1);
            DrawDiagonalTick(c, inner, outer, thick, col, 1, -1);
            DrawDiagonalTick(c, inner, outer, thick, col, -1, 1);
            DrawDiagonalTick(c, inner, outer, thick, col, -1, -1);

            // 爆头/击杀额外画一个外圈, 强化"这一枪不一样"
            if (_hitmarkerHeadshot || _hitmarkerKill)
            {
                float r = outer + 5f + (1f - t) * 6f;
                DrawArcCentered(c, r, -0.4f, 0.4f, 22, new Color(col, col.A * 0.55f), 1.6f, true);
            }
        }

        /// <summary>画一条命中标记的斜线 (sx/sy 为象限方向)。</summary>
        private void DrawDiagonalTick(Vector2 c, float inner, float outer, float thick,
            Color col, float sx, float sy)
        {
            // 注意: 目标类型 new 不会穿过 .Normalized() / 运算符传给构造器,
            // 因此这里必须显式写 Vector2。
            Vector2 dir = new Vector2(sx, sy).Normalized();
            Vector2 a = c + dir * inner;
            Vector2 b = c + dir * outer;
            // 用两条平行细线模拟"有厚度的斜线", 避免单条 DrawLine 在细线上发虚。
            // 法向量 = 方向旋转 90 度 (x,y) -> (-y,x); 不用 Vector2.Cross/Orthogonal,
            // 因为它们是静态方法, 直接写分量最不容易出错。
            Vector2 n = new Vector2(-dir.Y, dir.X) * (thick * 0.5f);
            DrawLineRaw(a + n, b + n, col, thick);
            DrawLineRaw(a - n, b - n, col, thick);
            DrawLineRaw(a, b, col, thick);
        }

        // ==================================================================
        //  绘制: 左下 生命 / 护甲
        // ==================================================================

        private void DrawHealthArmor()
        {
            float m = HudTokens.Margin;
            float w = 210f;
            float x = m;
            float y = Size.Y - m - 46f;

            // 【生命/护甲区加底板 (§CR)】
            //
            // 与弹药区同一个毛病: 血量数字、"/ 100"、"生命"标签、"护甲 n"
            // 全部直接画在 3D 场景上, 只有 13px 的血条自己有底。
            // 实算 (无底板): "生命"标签 TextFaint@0.8 在中间调 0.35 下 CR=1.57,
            // 亮场 0.60 下 2.26 —— 标签等于没画。
            // 加 TextBg(0.85) 底板后与场景解耦: 正文色 13.17~16.94, TextDim 4.27~6.19。
            // 底板从数字上沿 (y-26) 盖到护甲行下沿 (y+31)。
            DrawRect(new Rect2(x - 6f, y - 30f, w + 42f, 63f), HudTokens.TextBg);

            // ---- 生命 ----
            float hp = _maxHealth > 0f ? Math.Clamp(_health / _maxHealth, 0f, 1f) : 0f;
            Color hpCol = HudTokens.HealthColorFor(hp);

            // 危急时脉动: 用正弦让红条"呼吸", 比静态红色更能引起注意
            if (hp <= 0.3f)
            {
                float pulse = 0.75f + 0.25f * (float)Math.Sin(_now * 7.0);
                hpCol = new Color(hpCol, Math.Min(1f, hpCol.A * pulse + 0.25f));
            }

            DrawBar(new Rect2(x, y, w, 13f), hp, hudBg(), hpCol);
            HudTokens.TextOutlined(this, $"{(int)Math.Ceiling(_health)}",
                new Vector2(x, y - 26f), hpCol, HudTokens.FontLarge, 3);
            HudTokens.DrawText(this, $"/ {(int)_maxHealth}",
                new Vector2(x + HudTokens.Measure(this, $"{(int)Math.Ceiling(_health)}",
                    HudTokens.FontLarge).X + 4f, y - 18f), HudTokens.TextDim, HudTokens.FontBody);
            // "生命" 标签: 从 TextFaint@0.8 (合成后 CR 1.57~2.26) 升到 Text 不透明。
            // 它只是标签不是数据, 字号不升, 但**颜色必须过线** ——
            // 有底板兜底之后它是 CR 13 以上, 不再是"画了但看不见"。
            HudTokens.DrawText(this, "生命", new Vector2(x + w - 24f, y - 18f),
                HudTokens.Text, HudTokens.FontSmall);

            // ---- 护甲 ----
            if (_maxArmor > 0f)
            {
                float ay = y + 18f;
                float ap = Math.Clamp(_armor / _maxArmor, 0f, 1f);
                DrawBar(new Rect2(x, ay, w * 0.72f, 8f), ap, hudBg(), HudTokens.ArmorColor);
                HudTokens.DrawText(this, $"护甲 {(int)Math.Ceiling(_armor)}",
                    new Vector2(x, ay + 11f), HudTokens.TextDim, HudTokens.FontSmall);
            }
        }

        // ==================================================================
        //  绘制: 右下 弹药
        // ==================================================================

        private void DrawAmmo()
        {
            float m = HudTokens.Margin;
            float right = Size.X - m;
            float y = Size.Y - m - 46f;

            // 【弹药不适用: 近战 / 投掷物】
            //
            // 原来这里无条件画 "_magAmmo / _reserveAmmo", 于是拿刀的时候
            // 右下角显示"30 / 120"还带一条弹药比例条 —— 纯噪声, 而且
            // "按 R 装填"会对着一把刀喊出来。
            //
            // 改成: 不适用时**不画弹药数字与比例条**, 只画武器槽位条 (它自己会说
            // 当前是哪一格)。空仓提示也一并跳过 —— 近战没有"空仓"这个概念。
            bool ammoNA = _magAmmo < 0;

            string magText = ammoNA
                ? ""
                : (_reloading ? "--" : _magAmmo.ToString());
            Color magCol = _reloading
                ? HudTokens.TextDim
                : HudTokens.AmmoColorFor(_magAmmo, _magSize);

            // 【弹药区整块加底板 (§CR)】
            //
            // 原来这块**一个底板都没有**: 弹匣数字、备弹 "/ 120"、"护甲 n"、
            // "换弹中"、"按 R 装填" 全部直接画在 3D 场景上。亮场景 (雪地/天空/白墙)
            // 下实算的对比度:
            //     中间调 0.35: "按 R 装填" AmmoEmpty = 1.32, 备弹 TextDim = 1.12
            //     亮场   0.60: "按 R 装填" = 2.14,          备弹 = 1.44
            // 即"弹匣空了必须按 R"这条**空手等死级**信息在亮场景下几乎不可见。
            //
            // 加一块 TextBg(alpha 0.85) 底板后对比度与场景亮度解耦:
            //     AmmoEmpty 3.91~5.50,  TextDim 4.27~6.19,  Text 13.17~16.94
            // 底板只覆盖弹药真正要画的那块 (数字上沿 y-44 到提示下沿 y+48),
            // 近战/投掷物整块跳过 —— 那里没有弹药可显示, 画个空板是噪声。
            if (!ammoNA)
            {
                DrawRect(new Rect2(right - 170f, y - 44f, 176f, 92f), HudTokens.TextBg);
            }

            if (!ammoNA)
            {
                Vector2 magSz = HudTokens.Measure(this, magText, HudTokens.FontXLarge);
                HudTokens.TextOutlined(this, magText,
                    new Vector2(right - magSz.X, y - 12f), magCol, HudTokens.FontXLarge, 3);
            }

            // 备弹: 弹匣右侧下方
            string resText = (!ammoNA && _reserveAmmo > 0) ? $"/ {_reserveAmmo}" : "";
            if (!string.IsNullOrEmpty(resText))
            {
                Vector2 rs = HudTokens.Measure(this, resText, HudTokens.FontLarge);
                HudTokens.DrawText(this, resText,
                    new Vector2(right - rs.X, y + 16f), HudTokens.TextDim, HudTokens.FontLarge);
            }

            // 低弹药: 弹匣容量条 + 提示
            if (_magSize > 0 && !_reloading && _magAmmo > 0)
            {
                float p = Math.Clamp((float)_magAmmo / _magSize, 0f, 1f);
                float bw = 120f;
                DrawBar(new Rect2(right - bw, y - 22f, bw, 4f), p, hudBg(), magCol);
            }

            if (_reloading)
            {
                // 字号与"按 R 装填"保持一致 (§BS 已把它升到 FontBody, 这里跟到 FontMedium):
                // 两条提示都是"我该按键", 大小必须一样, 否则换弹那条又缩回小字。
                HudTokens.TextRight(this, "换弹中", new Vector2(right, y + 34f),
                    HudTokens.AmmoLow, HudTokens.FontMedium);
            }
            else if (_magAmmo == 0 && !ammoNA)
            {
                // 空仓是最需要提醒的状态 —— 用大字直接说。
                // ammoNA 时不喊: 近战没有"空仓", 对着刀喊"按 R 装填"是噪声。
                //
                // 【字号: FontBody → FontMedium (§CR)】
                // §BS 把它从 FontSmall(11) 升到 FontBody(13), 但 FontBody 在目标机型
                // 1366x768 下只有 13*0.853 = **11.1px**, 仍低于"需要主动读的状态文字"
                // 的 13px 阈值。而这条是空手等死级的信息, 必须过线。
                // FontMedium(17) → 17*0.853 = **14.5px**, 过线。
                // 没用 FontLarge(26): 旁边就是 FontXLarge 的弹匣数字, 再大就压过去了。
                HudTokens.TextRight(this, "按 R 装填", new Vector2(right, y + 34f),
                    HudTokens.AmmoEmpty, HudTokens.FontMedium);
            }
        }

        // ==================================================================
        //  绘制: 武器槽位条 (弹药上方)
        // ==================================================================

        private void DrawWeaponSlots()
        {
            if (_slots.Count == 0) return;

            float m = HudTokens.Margin;
            float slotW = 96f, slotH = 22f, gap = 5f;
            float totalW = _slots.Count * slotW + (_slots.Count - 1) * gap;
            float x = Size.X - m - totalW;
            float y = Size.Y - m - 46f - 40f;

            foreach (var s in _slots)
            {
                var r = new Rect2(x, y, slotW, slotH);
                var bg = s.Active ? new Color(HudTokens.PanelBg.R, HudTokens.PanelBg.G,
                    HudTokens.PanelBg.B, 0.92f) : new Color(0.03f, 0.04f, 0.06f, 0.45f);
                DrawRect(r, bg);

                // 激活槽位画一条队伍色高亮条 (左缘), 未激活画暗边
                if (s.Active)
                    DrawRect(new Rect2(r.Position, new Vector2(2.5f, r.Size.Y)), HudTokens.TeamColor(CurrentTeam()));
                else
                    DrawRect(new Rect2(r.Position, new Vector2(r.Size.X, 1f)), HudTokens.PanelEdge);

                // 槽位号
                HudTokens.DrawText(this, s.Slot.ToString(), r.Position + new Vector2(7f, 4f),
                    s.Active ? HudTokens.Text : HudTokens.TextFaint, HudTokens.FontBody);

                // 名称 (截断到能放下)
                string label = Truncate(s.Label, slotW - 46f);
                HudTokens.DrawText(this, label, r.Position + new Vector2(20f, 4f),
                    s.Active ? HudTokens.Text : HudTokens.TextDim, HudTokens.FontBody);

                // 换弹中: 右下角一个小标记
                if (s.Reloading)
                {
                    var dot = r.End - new Vector2(8f, 8f);
                    DrawCircleCentered(dot, 3f, HudTokens.AmmoLow);
                }

                x += slotW + gap;
            }
        }

        private Team CurrentTeam()
        {
            var st = IronFlow.Game.GameSession.Instance?.State;
            return st?.Local?.Team ?? Team.None;
        }

        // ==================================================================
        //  绘制: 顶部中央 比分 / 计时 / 阶段
        // ==================================================================

        private void DrawTopScore()
        {
            float cx = Size.X * 0.5f;
            float y = 12f;

            // ---- 底板 ----
            float panelW = 330f, panelH = 46f;
            var panel = new Rect2(cx - panelW * 0.5f, y, panelW, panelH);
            DrawRect(panel, HudTokens.PanelBg);
            DrawRect(new Rect2(panel.Position, new Vector2(panel.Size.X, 1f)), HudTokens.PanelEdge);

            // ---- 比分 ----
            string redText = _redScore.ToString();
            string blueText = _blueScore.ToString();
            float numSize = HudTokens.FontLarge;
            Vector2 rs = HudTokens.Measure(this, redText, (int)numSize);
            Vector2 bs = HudTokens.Measure(this, blueText, (int)numSize);

            float numY = y + 6f;
            float sepX = cx;

            HudTokens.TextOutlined(this, redText,
                new Vector2(sepX - 30f - rs.X, numY), HudTokens.TeamColor(Team.Red), (int)numSize, 3);
            HudTokens.TextOutlined(this, blueText,
                new Vector2(sepX + 30f, numY), HudTokens.TeamColor(Team.Blue), (int)numSize, 3);

            // 分隔符
            HudTokens.TextCentered(this, ":", new Vector2(sepX, numY + 12f),
                HudTokens.TextDim, (int)HudTokens.FontMedium);

            // ---- 计时 ----
            if (_timerSeconds >= 0f)
            {
                bool urgent = _timerSeconds <= 10f;
                Color tc = urgent ? HudTokens.HealthCritical : HudTokens.Text;
                string clock = urgent
                    ? HudTokens.FormatShortClock(_timerSeconds)
                    : HudTokens.FormatClock(_timerSeconds);
                HudTokens.TextCentered(this, clock, new Vector2(cx, y + panelH + 2f),
                    tc, (int)HudTokens.FontMedium);
            }

            // ---- 阶段文案 ----
            if (!string.IsNullOrEmpty(_phaseText))
            {
                HudTokens.TextCentered(this, _phaseText,
                    new Vector2(cx, y + panelH + ( _timerSeconds >= 0f ? 22f : 2f)),
                    HudTokens.TextDim, (int)HudTokens.FontSmall);
            }

            // ---- 左上角模式标签 ----
            if (!string.IsNullOrEmpty(_modeLabel))
                HudTokens.DrawText(this, _modeLabel,
                    new Vector2(HudTokens.Margin, HudTokens.Margin * 0.5f),
                    HudTokens.TextFaint, (int)HudTokens.FontSmall);
        }

        // ==================================================================
        //  绘制: C4 状态与目标物进度条
        // ==================================================================

        private void DrawBombStatus()
        {
            var b = _bomb;
            bool showBanner = b.Present || b.Planted || b.Defused || b.Exploded;
            bool showProgress = b.Progress01 > 0.001f && b.Progress01 < 0.999f;
            if (!showBanner && !showProgress) return;

            float cx = Size.X * 0.5f;
            float y = Size.Y - HudTokens.Margin - 118f;

            // 【进度文字与 C4 徽标的纵向让位 (§CR)】
            //
            // 徽标底边在 y-4+24 = y+20, 进度条顶边在 y+28。
            // 原来进度文字画在 r.Y-18 = y+10 —— **落在徽标矩形内部**, 两者直接压字。
            // 只有"徽标+进度同时显示"时才撞 (下包/拆包期间包一定在场, 所以这个组合
            // 是爆破模式的常态, 不是边角情况)。
            //
            // 让位: 徽标可见时把进度条整体下移到 y+46 (文字 y+24, 正好在徽标底边 y+20
            // 之下 4px), 徽标不可见时保持原位 y+28。
            // 下移后进度条底边 = y+56, 仍距屏幕底边 Margin 有余量, 不越界。
            float progY = y + (showBanner ? 46f : 28f);

            // ---- C4 徽标 ----
            if (showBanner)
            {
                string line;
                Color col;

                if (b.Exploded) { line = "C4 已起爆"; col = HudTokens.BombDanger; }
                else if (b.Defused) { line = "C4 已被拆除"; col = HudTokens.DefuseProgress; }
                else if (b.Planted)
                {
                    line = b.TimeToExplode > 0f
                        ? $"C4 已放置 · {b.SiteId} · 引信 {HudTokens.FormatShortClock(b.TimeToExplode)}"
                        : $"C4 已放置 · {b.SiteId}";
                    col = HudTokens.BombDanger;
                }
                else if (b.CarriedByLocal) { line = $"你持有 C4 · 目标包点 {b.SiteId}"; col = HudTokens.BombColor; }
                else { line = $"C4 在 {b.CarrierLabel()}手中 · 包点 {b.SiteId}"; col = HudTokens.BombColor; }

                Vector2 ts = HudTokens.Measure(this, line, (int)HudTokens.FontMedium);
                var bg = new Rect2(cx - ts.X * 0.5f - 10f, y - 4f, ts.X + 20f, 24f);
                DrawRect(bg, HudTokens.PanelBg);
                DrawRect(new Rect2(bg.Position, new Vector2(2f, bg.Size.Y)), col);
                HudTokens.TextOutlined(this, line,
                    new Vector2(cx - ts.X * 0.5f, y), col, (int)HudTokens.FontMedium, 3);
            }

            // ---- 下包 / 拆包进度条 ----
            if (showProgress)
            {
                float bw = 240f, bh = 10f;
                var r = new Rect2(cx - bw * 0.5f, progY, bw, bh);
                Color pc = b.Defusing ? HudTokens.DefuseProgress : HudTokens.PlantProgress;
                string label = b.Defusing ? "拆包中" : "下包中";

                // 【进度文字: 加底板 + 升字号 (§CR)】
                // "下包中 63%" 是爆破模式的胜负关键 —— 差 1% 就是赢或输,
                // 玩家必须能读到它, 而它原来是 FontSmall(11) → 1366x768 下 9.4px,
                // 且直接画在场景上 (进度条自己有底, 它上面的字没有)。
                // 加 TextBg 底板 + FontSmall → FontMedium: 1366x768 下 14.5px,
                // 且 PlantProgress/DefuseProgress 对底板的 CR 是场景无关的定值。
                string pctText = $"{label} {(int)(b.Progress01 * 100f)}%";
                Vector2 ps = HudTokens.Measure(this, pctText, HudTokens.FontMedium);
                float py = r.Position.Y - 22f;
                DrawRect(new Rect2(cx - ps.X * 0.5f - 6f, py - 3f,
                    ps.X + 12f, HudTokens.FontMedium + 6f), HudTokens.TextBg);
                HudTokens.DrawText(this, pctText,
                    new Vector2(cx - ps.X * 0.5f, py), pc, HudTokens.FontMedium);

                DrawBar(r, b.Progress01, hudBg(), pc);
            }
        }

        // ==================================================================
        //  绘制: 提示 / 死亡遮罩
        // ==================================================================

        private void DrawHints()
        {
            // 【"按 M / TAB" 必须看得见 (§CR)】
            //
            // 原来是 `new Color(TextFaint, 0.55f)` 直接画在 3D 场景上, 没有任何底板。
            // 实算 (WCAG 相对亮度比, 半透明先按 src*a+dst*(1-a) 合成再算):
            //     暗场 0.05 → CR 1.59 / 中间调 0.35 → 1.36 / 亮场 0.60 → 1.71
            // 连 3.0 下限的一半都不到 —— 这两条功能提示等于不存在。
            //
            // 现在: 加一块 TextBg 底板 (alpha 0.85) + 文字升到 Text(不透明) + FontMedium。
            // 底板把"场景亮度"这个不可控变量挡在外面, 文字对比度就变成可算的定值:
            //     暗场 16.94 / 中间调 14.71 / 亮场 13.64 / 亮白 13.17 —— 全部远高于 4.5。
            // 字号 FontSmall → FontMedium: 1366x768 下 11.9px → 14.5px。
            string hint = !_mapExpanded
                ? "M 战术地图   TAB 计分板"
                : "按 M 收起战术地图";

            // 【放底部居中, 不放左下角 (§CR)】
            //
            // 原来贴左下角 (x=Margin)。加了底板之后那个位置**会压住生命/护甲块**:
            //   生命块竖带 [y-26, 护甲字底] = [810, 879] @900 高, 底板要 [806, 883];
            //   提示贴左下则底板 [862, 885] —— **两者重叠 21px**。
            // 实算过三档分辨率, 底部居中横向都空得开 (1366: 板 [577,789],
            // 生命块右界 270, 弹药块左界 1178 —— 两侧各余 300px 以上)。
            // 位置意图不变: 仍然在屏幕底部、不抢中央准星视线。
            float y = Size.Y - HudTokens.Margin - HudTokens.FontMedium;
            Vector2 hs = HudTokens.Measure(this, hint, HudTokens.FontMedium);
            float x = Size.X * 0.5f - hs.X * 0.5f;

            var plate = new Rect2(new Vector2(x, y) - new Vector2(6f, 3f),
                new Vector2(hs.X + 12f, HudTokens.FontMedium + 6f));
            DrawRect(plate, HudTokens.TextBg);
            HudTokens.DrawText(this, hint, new Vector2(x, y),
                HudTokens.Text, HudTokens.FontMedium);
        }

        private void DrawRespawnOverlay()
        {
            if (_respawnCountdown < 0f) return;

            Vector2 c = Size * 0.5f;

            // 半透明压暗, 让"你已阵亡"成为屏幕上唯一的事
            DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.02f, 0.02f, 0.04f, 0.45f));

            HudTokens.TextOutlinedCentered(this, "已阵亡", c + new Vector2(0f, -46f),
                HudTokens.HealthCritical, HudTokens.FontXLarge, 4);

            if (_respawnCountdown > 0f)
            {
                string cd = $"{Math.Ceiling(_respawnCountdown)}";
                HudTokens.TextOutlinedCentered(this, cd, c + new Vector2(0f, 8f),
                    HudTokens.Text, HudTokens.FontXLarge, 4);
                HudTokens.TextCentered(this, "秒后重新部署", c + new Vector2(0f, 44f),
                    HudTokens.TextDim, (int)HudTokens.FontBody);
            }
            else
            {
                HudTokens.TextCentered(this, "等待重新部署…", c + new Vector2(0f, 16f),
                    HudTokens.TextDim, (int)HudTokens.FontBody);
            }
        }

        // ==================================================================
        //  绘制小工具
        // ==================================================================

        private static Color hudBg() => new(0.02f, 0.03f, 0.05f, 0.62f);

        private void DrawRectThick(Vector2 pos, Vector2 size, Color col) => DrawRect(new Rect2(pos, size), col);

        private void DrawCircleCentered(Vector2 c, float r, Color col) => DrawCircle(c, r, col);

        private void DrawLineRaw(Vector2 a, Vector2 b, Color col, float width)
            => DrawLine(a, b, col, width);

        /// <summary>画一条进度条 (底 + 填充 + 高光边)。</summary>
        private void DrawBar(Rect2 r, float p01, Color bg, Color fill)
        {
            float p = float.IsNaN(p01) ? 0f : Math.Clamp(p01, 0f, 1f);
            DrawRect(r, bg);
            if (p > 0.001f)
            {
                var f = new Rect2(r.Position, new Vector2(r.Size.X * p, r.Size.Y));
                DrawRect(f, fill);
                // 顶部一条更亮的高光, 让条"有厚度"
                DrawRect(new Rect2(f.Position, new Vector2(f.Size.X, 1.5f)),
                    new Color(1f, 1f, 1f, 0.18f));
            }
        }

        /// <summary>圆弧 (角度用弧度, 与 Godot 的 DrawArc 一致)。</summary>
        private void DrawArcCentered(Vector2 c, float radius, float fromDeg, float toDeg,
            int points, Color col, float width, bool antialiased)
        {
            float from = fromDeg * (float)Math.PI / 180f;
            float to = toDeg * (float)Math.PI / 180f;
            DrawArc(c, radius, from, to, points, col, width, antialiased);
        }

        /// <summary>按像素宽度截断文本, 超出部分加省略号。</summary>
        private string Truncate(string s, float maxWidth)
        {
            if (string.IsNullOrEmpty(s)) return "";
            Vector2 full = HudTokens.Measure(this, s, (int)HudTokens.FontBody);
            if (full.X <= maxWidth) return s;

            // 从尾部逐字删, 直到放得下 (文本短, 线性扫描足够)
            for (int n = s.Length - 1; n > 0; n--)
            {
                string candidate = s.Substring(0, n) + "…";
                if (HudTokens.Measure(this, candidate, (int)HudTokens.FontBody).X <= maxWidth)
                    return candidate;
            }
            return "…";
        }
    }

    /// <summary>BombStatusView 的小扩展: 持包者显示名 (HUD 用)。</summary>
    public static class BombStatusViewExtensions
    {
        /// <summary>持包者的显示名。拿不到时返回"队友"。</summary>
        public static string CarrierLabel(this BombStatusView v)
        {
            var st = IronFlow.Game.GameSession.Instance?.State;
            if (st == null) return "队友";
            int id = -1;
            // BombStatusView 不持有 id, 因此从 RuntimeState 反查
            foreach (var kv in st.Units)
            {
                if (kv.Value != null && kv.Value.CarriesBomb) { id = kv.Key; break; }
            }
            if (id < 0) return "队友";
            var intel = st.Units[id];
            return string.IsNullOrEmpty(intel.Name) ? $"#{id}" : intel.Name;
        }
    }
}