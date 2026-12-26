using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisorAiOnline;

/// <summary>
/// 给 SpireAdvisor 的"自动爬塔"划范围，让三种玩法互不串线：
///   1. 自动爬塔只在单人局内有效。在联机对局（包括带 AI 队友的房主局）、大厅、主菜单里打开的一律关掉；
///      离开打开它的那一局（打完、放弃、退出）也自动关掉，不会留到下一局。
///      SpireAdvisor 自己没有这层限制，它的切换键在哪个场景都响应；而 AdvisorBridge 又放行了联机局的选路决策，
///      不拦的话它会在联机局里替房主点下一个房间，回到单人局后还会接着接管下一局。
///   2. 顶栏"胜率"只在 AI 接手时显示。SpireAdvisor 自己的开关是"单人局里一直显示"。
///   3. 自动爬塔开 / 关的时候在屏幕顶部提示一下：SpireAdvisor 的 HUD 默认收起，否则看不出是谁在操作。
///      这个提示在主菜单也会出现，所以 ToastUi 的收起检查在这里每帧也调一次（那里原本只挂在 NRun._Process 上）。
/// SpireAdvisor 的类型在另一个程序集里，全部走反射。
/// </summary>
internal static class AutoPlayScope
{
	private static bool _installed;

	/// <summary>补丁在主线程上跑，安装可能在后台线程；挡住两边之间的重排。</summary>
	private static volatile bool _scopeReady;

	private static volatile bool _winRateReady;

	// ---- SpireAdvisor 1.7.4 的成员，安装时按名字找 ----
	private static FieldInfo? _entryLoop;             // SpireAdvisor.Entry.Loop
	private static FieldInfo? _loopAutoPlay;          // AdvisorLoop._autoPlay
	private static PropertyInfo? _autoPlayEnabled;    // AutoPlay.Enabled
	private static MethodInfo? _autoPlayResetPending; // AutoPlay.ResetPending()

	// 只是让 SpireAdvisor 自己的界面跟上，缺了不影响上面的限制
	private static FieldInfo? _entryConfig;                 // SpireAdvisor.Entry.Config
	private static PropertyInfo? _configAutoplayKey;        // Config.AutoplayKey
	private static FieldInfo? _loopSettings;                // AdvisorLoop._settings
	private static MethodInfo? _settingsRefresh;            // SettingsPanel.RefreshFromConfig()
	private static MethodInfo? _loopRefreshBackgroundGuard; // AdvisorLoop.RefreshBackgroundGuard()
	private static MethodInfo? _loopRender;                 // AdvisorLoop.Render()

	/// <summary>自动爬塔正在接手的那一局。不在这一局里了就把它关掉。</summary>
	private static RunState? _autoRun;

	/// <summary>上一帧自动爬塔是不是开着。只在状态变化的时候提示。</summary>
	private static bool _wasOn;

	// 两个补丁第一次被真正调用时各记一行：审计工具只能证明补丁绑得上，证明不了运行时会经过它
	private static bool _tickProbed;

	private static bool _syncProbed;

	/// <summary>SpireAdvisor 没加载时什么也不做；它加载了就装补丁，哪一半装不上就只停用那一半。</summary>
	internal static void Install(Harmony harmony)
	{
		if (_installed)
		{
			return;
		}
		_installed = true;
		try
		{
			Assembly? advisor = AdvisorBridge.LoadedAssembly("SpireAdvisor");
			Type? entry = advisor?.GetType("SpireAdvisor.Entry");
			Type? loop = advisor?.GetType("SpireAdvisor.Advisor.AdvisorLoop");
			Type? autoPlay = advisor?.GetType("SpireAdvisor.Game.AutoPlay");
			Type? settings = advisor?.GetType("SpireAdvisor.Ui.SettingsPanel");
			Type? config = advisor?.GetType("SpireAdvisor.Config");
			Type? topBar = advisor?.GetType("SpireAdvisor.Ui.TopBarWinRate");
			if (advisor == null || entry == null || loop == null || autoPlay == null)
			{
				ModLog.Warn("SpireAdvisor 的类型不齐（版本不是 1.7.4？）：自动爬塔的范围限制和顶栏胜率的开关都没有安装，"
					+ "请不要在联机对局里打开它的自动爬塔。");
				return;
			}
			_entryLoop = AccessTools.Field(entry, "Loop");
			_loopAutoPlay = AccessTools.Field(loop, "_autoPlay");
			_autoPlayEnabled = AccessTools.Property(autoPlay, "Enabled");
			bool canRead = _entryLoop != null && _loopAutoPlay != null && _autoPlayEnabled?.GetGetMethod(nonPublic: true) != null;
			bool canWrite = canRead && _autoPlayEnabled!.GetSetMethod(nonPublic: true) != null;

			if (!ModConfig.AutoPlaySoloOnly)
			{
				ModLog.Info("自动爬塔的范围限制按配置关闭：SpireAdvisor 的自动爬塔在联机对局里也能打开。");
			}
			else
			{
				MethodInfo? tick = AccessTools.Method(autoPlay, "Tick", new[] { loop, typeof(double), typeof(bool) });
				_autoPlayResetPending = AccessTools.Method(autoPlay, "ResetPending", Type.EmptyTypes);
				if (!canWrite || tick == null || _autoPlayResetPending == null)
				{
					ModLog.Error("SpireAdvisor 的 AutoPlay 和 1.7.4 对不上，自动爬塔的范围限制没有安装：请不要在联机对局里打开它的自动爬塔。");
				}
				else
				{
					_entryConfig = AccessTools.Field(entry, "Config");
					_configAutoplayKey = config == null ? null : AccessTools.Property(config, "AutoplayKey");
					_loopSettings = AccessTools.Field(loop, "_settings");
					_settingsRefresh = settings == null ? null : AccessTools.Method(settings, "RefreshFromConfig", Type.EmptyTypes);
					_loopRefreshBackgroundGuard = AccessTools.Method(loop, "RefreshBackgroundGuard", Type.EmptyTypes);
					_loopRender = AccessTools.Method(loop, "Render", Type.EmptyTypes);
					harmony.Patch(tick, prefix: new HarmonyMethod(Declared(nameof(TickPrefix))));
					_scopeReady = true;
					ModLog.Info("自动爬塔的范围限制已安装：SpireAdvisor.AutoPlay.Tick（prefix）——只在单人局内有效，离开那一局自动关闭，开 / 关时屏幕提示。");
				}
			}

			if (!ModConfig.WinRateOnlyWithAutoPlay)
			{
				ModLog.Info("顶栏胜率按配置沿用 SpireAdvisor 自己的开关（show_topbar_winrate）。");
				return;
			}
			MethodInfo? sync = topBar == null || !canRead ? null : AccessTools.Method(topBar, "Sync", new[] { typeof(bool) });
			if (sync == null)
			{
				ModLog.Error("SpireAdvisor 的 TopBarWinRate / AdvisorLoop 和 1.7.4 对不上，顶栏胜率的开关没有安装："
					+ "想在单人局里不看到它，请把 SpireAdvisor 配置里的 show_topbar_winrate 设为 false。");
				return;
			}
			harmony.Patch(sync, prefix: new HarmonyMethod(Declared(nameof(SyncPrefix))));
			_winRateReady = true;
			ModLog.Info("顶栏胜率的开关已安装：SpireAdvisor.TopBarWinRate.Sync（prefix）——只在自动爬塔接手时显示。");
		}
		catch (Exception exception)
		{
			ModLog.Error("给 SpireAdvisor 的自动爬塔划范围时出错：请不要在联机对局里打开它的自动爬塔；"
				+ "想在单人局里不看到顶栏胜率，请把它的 show_topbar_winrate 设为 false。", exception);
		}
	}

	private static MethodInfo Declared(string name)
	{
		return AccessTools.DeclaredMethod(typeof(AutoPlayScope), name) ?? throw new MissingMethodException(typeof(AutoPlayScope).FullName, name);
	}

	/// <summary>
	/// 每帧在 SpireAdvisor 自己的 AutoPlay.Tick 之前跑。它每一帧都读 Enabled，所以这里把状态改掉就够了，
	/// 不用管是切换键、F11 面板还是配置文件把它打开的。
	/// </summary>
	private static void TickPrefix(object __instance)
	{
		if (!_scopeReady)
		{
			return;
		}
		try
		{
			// 主菜单和大厅里没有 NRun，ToastUi 的收起检查要在这里补上，否则提示会一直挂着
			ToastUi.Tick();
			if (!_tickProbed)
			{
				_tickProbed = true;
				ModLog.Info("自动爬塔的范围限制开始工作（AutoPlay.Tick 的前缀已在运行时被调用）。");
			}
			bool on = _autoPlayEnabled!.GetValue(__instance) is true;
			if (!on)
			{
				if (_wasOn)
				{
					ModLog.Info("自动爬塔：关。");
					ToastUi.Show("自动爬塔：关");
				}
				_wasOn = false;
				_autoRun = null;
				return;
			}
			RunState? run = CurrentSoloRun();
			if (!_wasOn || _autoRun == null)
			{
				// 这一帧刚被打开。只有单人局里才认，别的地方（联机对局、大厅、回放、主菜单）当场关掉
				if (run == null)
				{
					TurnOff(__instance, "当前不是单人局，自动爬塔没有开启");
					return;
				}
				_autoRun = run;
				_wasOn = true;
				string? key = _configAutoplayKey?.GetValue(_entryConfig?.GetValue(null)) as string;
				ModLog.Info("自动爬塔：开。只在这一局单人局里有效，离开这一局自动关闭。");
				ToastUi.Show(string.IsNullOrWhiteSpace(key) ? "自动爬塔：开" : "自动爬塔：开 · 再按 " + key + " 收回操作");
				return;
			}
			if (run == null || !ReferenceEquals(run, _autoRun))
			{
				TurnOff(__instance, "已经离开原来那一局，自动爬塔已关闭");
			}
		}
		catch (Exception exception)
		{
			ModLog.ErrorOnce("autoplay-scope", "限制自动爬塔的范围时出错。", exception);
		}
	}

	/// <summary>
	/// 顶栏胜率原来"只要在单人局里就同步"。AI 没接手时把参数改成"不在单人局里"，
	/// SpireAdvisor 自己就会把那一块藏起来；AI 接手后的下一帧它会重新画出来。
	/// </summary>
	private static void SyncPrefix(ref bool __0)
	{
		if (!_winRateReady)
		{
			return;
		}
		try
		{
			if (!_syncProbed)
			{
				_syncProbed = true;
				ModLog.Info("顶栏胜率的开关开始工作（TopBarWinRate.Sync 的前缀已在运行时被调用）。");
			}
			if (__0 && !IsAutoPlayOn())
			{
				__0 = false;
			}
		}
		catch (Exception exception)
		{
			// 不知道 AI 接没接手的时候宁可不显示
			__0 = false;
			ModLog.ErrorOnce("winrate-gate", "判断顶栏胜率该不该显示时出错。", exception);
		}
	}

	/// <summary>当前这一局是不是单人局；不是就返回 null。</summary>
	private static RunState? CurrentSoloRun()
	{
		RunManager? manager = RunManager.Instance;
		if (manager == null || !manager.IsInProgress)
		{
			return null;
		}
		INetGameService? service = manager.NetService;
		if (service == null || service.Type != NetGameType.Singleplayer)
		{
			return null;
		}
		return manager.DebugOnlyGetState();
	}

	private static bool IsAutoPlayOn()
	{
		object? loop = _entryLoop!.GetValue(null);
		object? autoPlay = loop == null ? null : _loopAutoPlay!.GetValue(loop);
		return autoPlay != null && _autoPlayEnabled!.GetValue(autoPlay) is true;
	}

	private static void TurnOff(object autoPlay, string reason)
	{
		_autoPlayEnabled!.SetValue(autoPlay, false);
		_autoPlayResetPending?.Invoke(autoPlay, null);
		_wasOn = false;
		_autoRun = null;
		ModLog.Info("自动爬塔已拦下并关闭：" + reason + "。");
		ToastUi.Show(reason);
		RefreshAdvisorUi();
	}

	/// <summary>
	/// 打开它的那几行代码已经按"开"刷新过界面（后台保活、HUD、设置面板里的开关），这里按实际状态再刷一遍。
	/// 这些成员缺了或者调用出错都不影响上面的限制本身。
	/// </summary>
	private static void RefreshAdvisorUi()
	{
		try
		{
			object? loop = _entryLoop?.GetValue(null);
			if (loop == null)
			{
				return;
			}
			_loopRefreshBackgroundGuard?.Invoke(loop, null);
			_loopRender?.Invoke(loop, null);
			object? settings = _loopSettings?.GetValue(loop);
			if (settings != null)
			{
				_settingsRefresh?.Invoke(settings, null);
			}
		}
		catch (Exception exception)
		{
			ModLog.WarnOnce("autoplay-scope-ui", "关闭自动爬塔后刷新 SpireAdvisor 的界面失败（不影响限制本身）：" + exception.Message);
		}
	}
}
