using Godot;
using System;
using System.Collections.Generic;

namespace IronFlow.Player
{
    /// <summary>
    /// 鼠标捕获 + 暂停闸门。解决两件事, 都是"能不能玩"级别的问题:
    ///
    /// <list type="number">
    /// <item><description>
    /// **鼠标捕获**。FPS 的前提是准星跟着鼠标动。本轮修改前全工程没有任何地方调用
    /// <c>Input.MouseMode</c>, 于是对局一开始系统光标就留在窗口里, 还会飞出窗口外,
    /// 玩家根本无法瞄准。现在进入场景树立刻置
    /// <see cref="Input.MouseModeEnum.Captured"/>: 光标被锁定并隐藏,
    /// <c>InputEventMouseMotion.Relative</c> 才能给出正确的相对位移。
    /// </description></item>
    /// <item><description>
    /// **ESC 暂停**。单机/离线原型必须给玩家一条退路: ESC 释放鼠标 + 弹出菜单 +
    /// 阻断玩家输入, 否则玩家连"回主菜单"都做不到。
    /// </description></item>
    /// </list>
    ///
    /// <para><b>如何阻断玩家输入 (与 PlayerController 的分工)</b></para>
    /// <para>
    /// 只有一条路径, 故意不做"组开关"之类的兜底 —— 兜底机制的失效模式是
    /// "恢复时忘了移回" → 输入永久失效, 比"没兜到"严重得多。
    /// 这里用显式类型安全的闸门:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <c>PlayerController.InputEnabled</c> (本轮为暂停新增的公开开关, 默认 true)。
    /// 装配层通过 <see cref="AttachController"/> 接线, 暂停即置 false, 恢复置 true。
    /// </description></item>
    /// <item><description>
    /// 装配层若忘了接线, <c>Controller == null</c>, 暂停只释放鼠标、不阻断移动 ——
    /// 这是**可诊断的降级**, 不是"输入永久死掉"。日志会打印未接线警告。
    /// </description></item>
    /// </list>
    ///
    /// <para><b>为什么用 ProcessMode.Disabled 而不是 SceneTree.Paused</b></para>
    /// <para>
    /// <c>GetTree().Paused</c> 会冻住**整棵树**, 那么 PauseMenu 自己也停了,
    /// 玩家点不到"继续"按钮 —— 死锁。所以这里只冻结显式登记的节点
    /// (<see cref="RegisterFreezable"/>), 菜单与本节点保持
    /// <see cref="Node.ProcessModeEnum.Always"/>。
    /// 责任划分与 <c>IronFlow.MapUI.TacticalMapView.ShouldFreezeWorld</c> 一致 ——
    /// 见 <c>IronFlow.UI.PauseMenu</c> 的说明。
    /// </para>
    /// </summary>
    public partial class InputCapture : Node
    {
        // ==================================================================
        //  常量
        // ==================================================================

        /// <summary>
        /// 失焦自动暂停的**冷却秒数**。
        /// 没有冷却的话, 平台在焦点抖动时会连发 focus_out/focus_in,
        /// 导致鼠标状态被来回设置, 表现成"光标在窗口边缘乱跳"。
        /// </summary>
        private const float FocusBounceCooldown = 0.25f;

        // ==================================================================
        //  导出配置
        // ==================================================================

        /// <summary>
        /// 失焦时是否自动暂停。默认 true —— 不自动暂停的话, 玩家 alt+Tab 回来
        /// 会看到一个"鼠标状态诡异"的画面, 而且这段时间角色仍在挨打。
        /// </summary>
        [Export] public bool PauseOnFocusLost { get; set; } = true;

        // ==================================================================
        //  公开状态
        // ==================================================================

        /// <summary>当前是否处于暂停状态。</summary>
        public bool IsPaused { get; private set; }

        /// <summary>本次暂停是怎么触发的 (给 PauseMenu 显示不同文案用)。</summary>
        public PauseReason PauseReason { get; private set; } = PauseReason.None;

        /// <summary>
        /// 暂停态变化。参数 = 是否已暂停。PauseMenu 订阅它来决定显隐。
        /// </summary>
        public event Action<bool>? PauseChanged;

        /// <summary>已接线的本地玩家控制器 (可为 null, 表示装配层没接线)。</summary>
        public PlayerController? Controller { get; private set; }

        /// <summary>装配层是否成功接上了控制器。false 时暂停不阻断移动 (见类注释)。</summary>
        public bool HasController { get; private set; }

        // ==================================================================
        //  内部状态
        // ==================================================================

        private double _now;
        private double _lastFocusToggle;
        private bool _escDownLastFrame;
        private bool _warnedNoController;
        private int _frame;
        private int _lastCancelFrame = -1;

        /// <summary>暂停时要冻结的节点 (由 RegisterFreezable 登记)。</summary>
        private readonly List<Node> _freezable = new();

        // ==================================================================
        //  对外接口
        // ==================================================================

        /// <summary>
        /// 接线本地玩家控制器。装配层在 spawn 完单位后调用一次即可。
        /// </summary>
        public void AttachController(PlayerController? controller)
        {
            // 换控制器时要把旧控制器的闸门恢复, 否则旧控制器会永远卡在"禁用输入"状态
            if (Controller != null && Controller != controller)
            {
                Controller.InputEnabled = true;
            }

            Controller = controller;
            HasController = controller != null;

            if (controller != null)
            {
                // 如果当前已经是暂停态, 新接线的控制器必须立刻继承这个状态,
                // 否则会出现"暂停中但新控制器还在读输入"的窗口期
                controller.InputEnabled = !IsPaused;
            }
            else if (!IsPaused && !_warnedNoController)
            {
                _warnedNoController = true;
                GD.Print("[Input] 警告: 未接线 PlayerController, 暂停将不阻断玩家移动/开火");
            }
        }

        /// <summary>
        /// 登记一个"暂停时要冻住"的节点 (通常是模式节点或单位根节点)。
        /// 只有登记过的节点会被冻结, 所以不会误伤 AI / HUD / 本节点自身。
        /// </summary>
        public void RegisterFreezable(Node? node)
        {
            if (node == null || _freezable.Contains(node)) return;
            _freezable.Add(node);

            // 如果登记时已经是暂停态, 新节点要立刻继承冻结状态
            if (IsPaused) node.ProcessMode = Node.ProcessModeEnum.Disabled;
        }

        /// <summary>请求暂停。reason 用于区分 ESC / 失焦, 只影响菜单文案。</summary>
        public void RequestPause(PauseReason reason)
        {
            if (IsPaused) return;

            IsPaused = true;
            PauseReason = reason;

            // ---- 鼠标: 立刻释放, 否则玩家看不到也点不了菜单按钮 ----
            Input.MouseMode = Input.MouseModeEnum.Visible;

            // ---- 世界侧: 冻结登记过的节点, **不**动 SceneTree.Paused (那会连菜单一起冻死) ----
            FreezeWorld(true);

            // ---- 玩家输入: 显式闸门 ----
            if (Controller != null) Controller.InputEnabled = false;

            PauseChanged?.Invoke(true);
            GD.Print($"[Input] 已暂停 (原因: {reason}), 鼠标已释放");
        }

        /// <summary>
        /// 恢复游戏。同步执行, 但**只应在一帧里被调用一次** ——
        /// ESC 的每帧去重 (见 <see cref="HandleCancelKey"/>) 保证了这一点。
        /// </summary>
        public void RequestResume()
        {
            if (!IsPaused) return;

            IsPaused = false;
            PauseReason = PauseReason.None;

            // 顺序: 先放开输入闸门, 再抓鼠标。
            // 反过来的话会出现"鼠标已锁定但输入还关着"的中间帧, 玩家会觉得"卡了一下"。
            if (Controller != null) Controller.InputEnabled = true;
            FreezeWorld(false);
            Input.MouseMode = Input.MouseModeEnum.Captured;

            PauseChanged?.Invoke(false);
            GD.Print("[Input] 已恢复, 鼠标重新捕获");
        }

        // ==================================================================
        //  生命周期
        // ==================================================================

        public override void _Ready()
        {
            // 本节点必须在"世界被冻结"时仍然处理输入与 _Process, 否则没人执行恢复。
            // 默认 Inherit 会继承父节点状态, 装配层冻住父节点就会连带停掉这里。
            ProcessMode = Node.ProcessModeEnum.Always;

            // ---- 鼠标捕获: 进场景树就抓, 这是 FPS 能玩的前提 ----
            Input.MouseMode = Input.MouseModeEnum.Captured;

            GD.Print("[Input] InputCapture 就绪, 鼠标已捕获 (Captured)");
        }

        /// <summary>
        /// 退出场景树时把鼠标还回去。
        /// 不做这一步, 玩家从对局回主菜单后光标仍是隐藏锁定的 —— 菜单点不了。
        /// </summary>
        public override void _ExitTree()
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
            base._ExitTree();
        }

        public override void _Notification(int what)
        {
            // ---- 窗口焦点变化 ----
            // 失焦 → 自动暂停 + 释放鼠标。没有这一步, 玩家 alt+Tab 切出去再切回来
            // 会碰上一个光标卡在怪异状态的窗口, 而且这段时间角色还在被打。
            if (what == NotificationApplicationFocusOut) OnApplicationFocusChanged(false);
            else if (what == NotificationApplicationFocusIn) OnApplicationFocusChanged(true);

            base._Notification(what);
        }

        public override void _Process(double delta)
        {
            _now += delta;
            _frame++;
            HandleCancelKey();
        }

        // ==================================================================
        //  ESC 处理
        // ==================================================================

        /// <summary>
        /// 暂停发生在哪一帧。用来防止"同一次 ESC 按下被算两次"。
        /// </summary>
        private int _pauseFrame = -1;

        private void HandleCancelKey()
        {
            // 上升沿检测必须**无条件**执行, 不能被 if / || 短路。
            // 反例 (会真的出 bug):
            //     if (Input.IsActionPressed("ui_cancel") || EscapeJustPressed())
            // 当 ui_cancel 为 true 时 `||` 短路, 上升沿状态停在旧值;
            // 等 ui_cancel 变 false 那一帧, 上升沿会"补发"一次。
            bool escDown = Input.IsKeyPressed(Key.Escape);
            bool escJustPressed = escDown && !_escDownLastFrame;
            _escDownLastFrame = escDown;

            // 两条并行通道。ui_cancel 是 Godot 内置的 ESC 动作, 但它的默认绑定
            // 在某些输入法/窗口管理下会被吞掉; 物理 keycode 作为第二条通道。
            // 两条在同一帧同时触发是常态 (它们就是同一个按键),
            // 所以下面必须再做一次"每帧只处理一次"的去重。
            bool cancel = escJustPressed || Input.IsActionJustPressed("ui_cancel");
            if (!cancel) return;

            // 每帧只认一次 ESC。没有这层去重的话:
            //   第 N 帧 keycode 通道触发 → RequestPause, IsPaused 立刻变 true
            //   同一帧 ui_cancel 通道又触发一次 → 这次看到 IsPaused == true → RequestResume
            // 结果就是"ESC 按下去菜单闪一下就自己关了"。
            if (_lastCancelFrame == _frame) return;
            _lastCancelFrame = _frame;

            if (IsPaused)
            {
                // 刚从别的暂停原因恢复过来的瞬间, 玩家可能还按着 ESC;
                // 要求暂停不是本帧发生的, 避免"恢复的同一帧又被 ESC 关掉"。
                if (_pauseFrame == _frame) return;
                RequestResume();
            }
            else
            {
                RequestPause(PauseReason.Escape);
                _pauseFrame = _frame;
            }
        }

        // ==================================================================
        //  焦点变化
        // ==================================================================

        /// <summary>
        /// 窗口获得/失去 OS 焦点。
        /// <para>失焦 → 自动暂停 + 释放鼠标 (若 <see cref="PauseOnFocusLost"/>)。</para>
        /// <para>
        /// 注意**获焦时不自动恢复**: 玩家可能是故意暂停后去回邮件的,
        /// 自动恢复会让他毫无准备地被拉回战场。获焦只负责把鼠标状态修正到
        /// "与当前暂停态一致", 真正的恢复交给玩家点"继续"。
        /// </para>
        /// </summary>
        private void OnApplicationFocusChanged(bool focused)
        {
            // 冷却: 平台可能在极短时间内连发 out/in, 不去抖会把鼠标模式来回切
            if (_now - _lastFocusToggle < FocusBounceCooldown) return;
            _lastFocusToggle = _now;

            if (!focused)
            {
                if (PauseOnFocusLost && !IsPaused) RequestPause(PauseReason.FocusLost);
                else Input.MouseMode = Input.MouseModeEnum.Visible;
                return;
            }

            // 重新获焦: 把鼠标状态修正回与暂停态一致
            // (暂停中 → Visible, 让菜单可点; 未暂停 → Captured)
            Input.MouseMode = IsPaused
                ? Input.MouseModeEnum.Visible
                : Input.MouseModeEnum.Captured;
        }

        // ==================================================================
        //  世界冻结
        // ==================================================================

        /// <summary>
        /// 冻结/解冻登记过的节点。
        /// <para>
        /// <b>不</b>使用 <c>GetTree().Paused</c>: 那会冻住整棵树, 包括 PauseMenu 自己,
        /// 玩家就点不到"继续"了。
        /// </para>
        /// <para>
        /// 也**不**递归扫全场景: 递归扫会把 AI / HUD 一并冻住, 而 AI 归任务 E 所有,
        /// 不在本轮改动范围内; HUD 冻结了计分板也就跟着坏。
        /// 因此只冻 <see cref="RegisterFreezable"/> 登记过的节点。
        /// </para>
        /// </summary>
        private void FreezeWorld(bool frozen)
        {
            var mode = frozen
                ? Node.ProcessModeEnum.Disabled
                : Node.ProcessModeEnum.Inherit;

            foreach (Node n in _freezable)
            {
                // 节点可能在暂停期间被释放 (换关卡/单位死亡), 必须判活
                if (!GodotObject.IsInstanceValid(n)) continue;
                n.ProcessMode = mode;
            }
        }
    }

    /// <summary>暂停的触发来源。只影响 PauseMenu 显示哪句提示, 不影响行为。</summary>
    public enum PauseReason
    {
        /// <summary>没有暂停。</summary>
        None = 0,

        /// <summary>玩家按了 ESC。</summary>
        Escape = 1,

        /// <summary>窗口失去 OS 焦点 (alt+Tab / 点别的窗口)。</summary>
        FocusLost = 2,
    }
}