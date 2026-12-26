using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisorAiOnline;

/// <summary>
/// 让 SpireAdvisor 在联机房主局里给出"下一个房间"的推荐。
/// SpireAdvisor 1.7.4 只支持单人局，拦在三处：
///   1. Scanner.Scan 开头 `Players.Count != 1` 就返回 Multiplayer；
///   2. RunContext.SeatScreen / SeatStatusBits（编码多人席位时调用）直接抛异常；
///   3. 高亮开关 Highlighter.Enabled 取自它自己的单人局配置。
/// 这里分别用 transpiler / 前缀 / 前后缀放行，并且只放行"选路"这一种决策：
/// 战斗、事件、商店等其它决策在联机局里照旧不介入。
/// SpireAdvisor 的类型在另一个 AssemblyLoadContext 里，全部走反射。
/// </summary>
internal static class AdvisorBridge
{
	internal static bool Ready { get; private set; }

	/// <summary>最近一秒半内，SpireAdvisor 的地图高亮里有没有我们的框。</summary>
	internal static bool BoxShown
	{
		get
		{
			return _boxShown && (Stopwatch.GetTimestamp() - _boxSetTicks) * 1000.0 / Stopwatch.Frequency < 1500.0;
		}
	}

	private static bool _boxShown;

	private static long _boxSetTicks;

	// SpireAdvisor 1.7.4 的枚举值。安装时按名字核对，核对不上就不装。
	private const int StateBusy = 2;

	private const int StateAuto = 3;

	private const int StateAsk = 4;

	private const int KindMap = 1;

	private const int VerbTravel = 6;

	private static FieldInfo? _scanState;

	private static FieldInfo? _scanNote;

	private static FieldInfo? _scanDecision;

	private static FieldInfo? _decisionKind;

	private static FieldInfo? _highlighterEnabled;

	private static FieldInfo? _entryLoop;

	private static MethodInfo? _askReply;

	private static FieldInfo? _verb;

	private static bool _forcedEnabled;

	private static bool _enabledBefore;

	private static (int row, double prob)? _lastLogged;

	private static string? _lastIntercepted;

	private static Type? _scanResultType;

	private static int _transpilerHits;

	private static bool _installFinished;

	/// <returns>true 表示处理完毕（不再需要重试）；能不能用看 <see cref="Ready"/>。SpireAdvisor 没加载时返回 false。</returns>
	internal static bool Install(Harmony harmony)
	{
		if (Ready)
		{
			return true;
		}
		if (_installFinished)
		{
			return true;
		}
		Assembly? advisor = LoadedAssembly("SpireAdvisor");
		if (advisor == null)
		{
			return false;
		}
		Type? scanner = advisor.GetType("SpireAdvisor.Decisions.Scanner");
		Type? scanResult = advisor.GetType("SpireAdvisor.Decisions.ScanResult");
		Type? scanState = advisor.GetType("SpireAdvisor.Decisions.ScanState");
		Type? runContext = advisor.GetType("SpireHost.Driver.RunContext");
		Type? decision = advisor.GetType("SpireHost.Driver.Decision");
		Type? decisionKind = advisor.GetType("SpireHost.Driver.DecisionKind");
		Type? legalAction = advisor.GetType("SpireHost.Driver.LegalAction");
		Type? verb = advisor.GetType("SpireHost.Driver.Verb");
		Type? highlighter = advisor.GetType("SpireAdvisor.Ui.Highlighter");
		Type? entry = advisor.GetType("SpireAdvisor.Entry");
		Type? loop = advisor.GetType("SpireAdvisor.Advisor.AdvisorLoop");
		if (scanner == null || scanResult == null || scanState == null || runContext == null || decision == null || decisionKind == null
			|| legalAction == null || verb == null || highlighter == null || entry == null || loop == null)
		{
			ModLog.Warn("SpireAdvisor 的类型不齐（版本不是 1.7.4？），选路推荐不可用。");
			_installFinished = true;
			return true;
		}
		if (Enum.GetName(scanState, StateBusy) != "Busy" || Enum.GetName(scanState, StateAsk) != "Ask"
			|| Enum.GetName(decisionKind, KindMap) != "Map" || Enum.GetName(verb, VerbTravel) != "Travel")
		{
			ModLog.Warn("SpireAdvisor 的枚举值和 1.7.4 对不上，选路推荐不可用。");
			_installFinished = true;
			return true;
		}
		MethodInfo? scan = AccessTools.Method(scanner, "Scan", Type.EmptyTypes);
		MethodInfo? buildDecision = AccessTools.Method(scanner, "BuildDecision");
		MethodInfo? seatScreen = AccessTools.Method(runContext, "SeatScreen", new[] { typeof(int) });
		MethodInfo? seatStatusBits = AccessTools.Method(runContext, "SeatStatusBits", new[] { typeof(int) });
		MethodInfo? set = AccessTools.Method(highlighter, "Set");
		if (scan == null || buildDecision == null || seatScreen == null || seatStatusBits == null || set == null)
		{
			ModLog.Warn("SpireAdvisor 的方法不齐（版本不是 1.7.4？），选路推荐不可用。");
			_installFinished = true;
			return true;
		}
		_scanState = AccessTools.Field(scanResult, "State");
		_scanResultType = scanResult;
		_scanNote = AccessTools.Field(scanResult, "Note");
		_scanDecision = AccessTools.Field(scanResult, "Decision");
		_decisionKind = AccessTools.Field(decision, "Kind");
		_highlighterEnabled = AccessTools.Field(highlighter, "Enabled");
		_entryLoop = AccessTools.Field(entry, "Loop");
		_askReply = AccessTools.PropertyGetter(loop, "AskReply");
		_verb = AccessTools.Field(legalAction, "Verb");
		if (_scanState == null || _scanNote == null || _scanDecision == null || _decisionKind == null || _highlighterEnabled == null
			|| _entryLoop == null || _askReply == null || _verb == null)
		{
			ModLog.Warn("SpireAdvisor 的字段不齐（版本不是 1.7.4？），选路推荐不可用。");
			_installFinished = true;
			return true;
		}

		// 这两个补丁按位置 / 名字绑定参数，先核对形状；对不上就不装，免得绑错参数
		bool buildShapeOk = LastParameterIs(buildDecision, scanResult);
		bool setShapeOk = HasParameters(set, "kind", "actions", "ranked", "auto");

		_transpilerHits = 0;
		harmony.Patch(scan,
			transpiler: new HarmonyMethod(Declared(nameof(ScanTranspiler))),
			postfix: new HarmonyMethod(Declared(nameof(ScanPostfix))));
		if (buildShapeOk)
		{
			harmony.Patch(buildDecision, prefix: new HarmonyMethod(Declared(nameof(BuildDecisionPrefix))));
		}
		else
		{
			ModLog.Warn("Scanner.BuildDecision 的参数和 1.7.4 对不上：不装'只放行选路'的前缀，由 Scan 的后置兜底。");
		}
		harmony.Patch(seatScreen, prefix: new HarmonyMethod(Declared(nameof(SeatScreenPrefix)).MakeGenericMethod(seatScreen.ReturnType)));
		harmony.Patch(seatStatusBits, prefix: new HarmonyMethod(Declared(nameof(SeatStatusBitsPrefix))));
		if (setShapeOk)
		{
			harmony.Patch(set,
				prefix: new HarmonyMethod(Declared(nameof(SetPrefix))),
				postfix: new HarmonyMethod(Declared(nameof(SetPostfix))));
		}
		if (_transpilerHits != 1 || !setShapeOk)
		{
			_installFinished = true;
			ModLog.Error($"选路推荐没有装全（Scanner.Scan 的人数判断命中 {_transpilerHits} 处，Highlighter.Set 形状正确={setShapeOk}），功能不可用。");
			return true;
		}
		_installFinished = true;
		Ready = true;
		ModLog.Info($"选路推荐补丁已安装：SpireAdvisor.Scanner.Scan（transpiler + postfix）"
			+ (buildShapeOk ? "、Scanner.BuildDecision（prefix）" : "（BuildDecision 未装）")
			+ "、RunContext.SeatScreen/SeatStatusBits（prefix）、Highlighter.Set（prefix + postfix）。");
		return true;
	}

	private static bool LastParameterIs(MethodInfo method, Type type)
	{
		ParameterInfo[] parameters = method.GetParameters();
		return parameters.Length > 0 && parameters[parameters.Length - 1].ParameterType == type;
	}

	private static bool HasParameters(MethodInfo method, params string[] names)
	{
		HashSet<string> actual = new HashSet<string>(method.GetParameters().Select((ParameterInfo parameter) => parameter.Name ?? ""));
		return names.All(actual.Contains);
	}

	internal static Assembly? LoadedAssembly(string name)
	{
		foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
		{
			try
			{
				if (assembly.GetName().Name == name)
				{
					return assembly;
				}
			}
			catch
			{
				// 忽略无法反射的程序集
			}
		}
		return null;
	}

	private static MethodInfo Declared(string name)
	{
		return AccessTools.DeclaredMethod(typeof(AdvisorBridge), name) ?? throw new MissingMethodException(typeof(AdvisorBridge).FullName, name);
	}

	/// <summary>transpiler 注入的调用目标。必须是 public，IL 里是直接 call。</summary>
	public static int ExpectedPlayerCount()
	{
		// SpireAdvisor 原文是 `runState.Players.Count != 1` 就早退。
		// 联机房主局且开关打开时，让右边的 1 变成当前人数，判断不成立，扫描继续往下走。
		if (!HintState.LiftGuard)
		{
			return 1;
		}
		try
		{
			return RunManager.Instance?.DebugOnlyGetState()?.Players.Count ?? 1;
		}
		catch
		{
			return 1;
		}
	}

	private static IEnumerable<CodeInstruction> ScanTranspiler(IEnumerable<CodeInstruction> instructions)
	{
		List<CodeInstruction> code = instructions.ToList();
		int replaced = 0;
		for (int i = 2; i < code.Count - 1; i++)
		{
			CodeInstruction instruction = code[i];
			if (instruction.opcode != OpCodes.Ldc_I4_1 || instruction.labels.Count != 0 || instruction.blocks.Count != 0)
			{
				continue;
			}
			CodeInstruction count = code[i - 1];
			CodeInstruction players = code[i - 2];
			if (NameOf(count.operand) != "get_Count" || (NameOf(players.operand) != "Players" && NameOf(players.operand) != "get_Players"))
			{
				continue;
			}
			if (code[i + 1].opcode.FlowControl != FlowControl.Cond_Branch)
			{
				continue;
			}
			ModLog.Info($"Scanner.Scan IL #{i}: {Describe(players)} / {Describe(count)} / ldc.i4.1 / {code[i + 1].opcode} -> 换成 AdvisorBridge.ExpectedPlayerCount()");
			instruction.opcode = OpCodes.Call;
			instruction.operand = Declared(nameof(ExpectedPlayerCount));
			replaced++;
		}
		if (replaced != 1)
		{
			ModLog.Warn($"Scanner.Scan 里找到 {replaced} 处人数判断（期望 1 处），选路推荐不会生效。IL 里的 ldc.i4.1 共 "
				+ code.Count((CodeInstruction c) => c.opcode == OpCodes.Ldc_I4_1) + " 处。");
		}
		_transpilerHits = replaced;
		return code;
	}

	private static string? NameOf(object? operand)
	{
		return operand is MemberInfo member ? member.Name : null;
	}

	private static string Describe(CodeInstruction instruction)
	{
		return instruction.operand is MemberInfo member ? (instruction.opcode.Name ?? "") + " " + member.DeclaringType?.Name + "::" + member.Name : instruction.opcode.Name ?? "";
	}

	/// <summary>
	/// 联机局里只让 SpireAdvisor 走到"选路"这一步：地图没打开就直接当"等待中"，
	/// 不去枚举战斗 / 事件 / 商店 / 奖励的决策（那些都是按单人局写的）。
	/// 地图打开时放行原版逻辑——原版里选路分支排在奖励、战斗、事件、商店前面。
	/// </summary>
	private static bool BuildDecisionPrefix(object __3, ref bool __result)
	{
		if (!HintState.LiftGuard)
		{
			return true;
		}
		NMapScreen? map = NMapScreen.Instance;
		if (map != null && GodotObject.IsInstanceValid(map) && map.IsOpen && map.IsTravelEnabled)
		{
			return true;
		}
		// __3 是 BuildDecision(RunManager rm, RunState run, Player me, ScanResult r) 的最后一个参数
		if (__3 != null && __3.GetType() == _scanResultType)
		{
			_scanNote!.SetValue(__3, "coop: map only");
		}
		__result = false;
		return false;
	}

	/// <summary>保险：地图打开但上面压着别的界面（选牌、奖励）时，原版可能扫出非选路决策，一律改回"等待中"。</summary>
	private static void ScanPostfix(object __result)
	{
		if (!HintState.LiftGuard)
		{
			return;
		}
		try
		{
			int state = (int)_scanState!.GetValue(__result)!;
			if (state != StateAsk && state != StateAuto)
			{
				return;
			}
			object? decision = _scanDecision!.GetValue(__result);
			if (decision != null && (int)_decisionKind!.GetValue(decision)! == KindMap)
			{
				return;
			}
			_scanState.SetValue(__result, Enum.ToObject(_scanState.FieldType, StateBusy));
			_scanNote!.SetValue(__result, "coop: map only");
			// 扫描每 100ms 一次，同样的决策只记一行
			string description = decision?.ToString() ?? "";
			if (description != _lastIntercepted)
			{
				_lastIntercepted = description;
				ModLog.Info("联机局里拦下了一个非选路决策：" + description);
			}
		}
		catch (Exception exception)
		{
			ModLog.Error("限制 SpireAdvisor 只做选路时出错。", exception);
		}
	}

	/// <summary>其它席位"正在看什么界面"。联机局里队友在等房主，按"没有决策"编码（DecisionKind.None）。</summary>
	private static bool SeatScreenPrefix<T>(ref T __result)
	{
		if (!ModConfig.Enabled || !HintState.InCoopHostRun())
		{
			return true;
		}
		__result = (T)Enum.ToObject(typeof(T), 0);
		return false;
	}

	/// <summary>其它席位的状态位（已前进 / 已投票 / 已准备……）。同上，按 0 编码。</summary>
	private static bool SeatStatusBitsPrefix(ref int __result)
	{
		if (!ModConfig.Enabled || !HintState.InCoopHostRun())
		{
			return true;
		}
		__result = 0;
		return false;
	}

	/// <summary>联机局里：只框概率最高的"前往下一个房间"，并且不管 SpireAdvisor 自己的高亮开关是开是关都画出来。</summary>
	private static bool SetPrefix(object __instance, object kind, object actions, ref IReadOnlyList<(int row, double prob)> ranked, bool auto)
	{
		if (!HintState.LiftGuard)
		{
			return true;
		}
		try
		{
			if (kind.ToString() == "Map" && !auto)
			{
				(int row, double prob)? top = PickTopTravel(actions);
				ranked = top.HasValue ? new List<(int row, double prob)> { top.Value } : new List<(int row, double prob)>();
			}
			if (kind.ToString() == "Map")
			{
				// 给地图上的状态提示用：这次有没有画出框。Set() 每次推理后调一次，之后每 400ms 为刷新位置重复调用
				_boxShown = ranked.Count > 0;
				_boxSetTicks = Stopwatch.GetTimestamp();
			}
			_enabledBefore = _highlighterEnabled!.GetValue(__instance) is bool flag && flag;
			_highlighterEnabled.SetValue(__instance, true);
			_forcedEnabled = true;
		}
		catch (Exception exception)
		{
			ModLog.Error("整理选路高亮时出错。", exception);
		}
		return true;
	}

	private static void SetPostfix(object __instance)
	{
		if (!_forcedEnabled)
		{
			return;
		}
		_forcedEnabled = false;
		try
		{
			_highlighterEnabled?.SetValue(__instance, _enabledBefore);
		}
		catch (Exception exception)
		{
			ModLog.Error("恢复 SpireAdvisor 高亮开关时出错。", exception);
		}
	}

	/// <summary>从 SpireAdvisor 拿到的推理结果里，挑出概率最高的"前往"动作及其行号。</summary>
	private static (int row, double prob)? PickTopTravel(object actions)
	{
		if (actions is not IEnumerable list)
		{
			return null;
		}
		object? advisorLoop = _entryLoop!.GetValue(null);
		if (advisorLoop == null || _askReply!.Invoke(advisorLoop, null) is not JsonObject reply || reply["actions"] is not JsonArray rows)
		{
			return null;
		}
		List<int> verbs = new List<int>();
		foreach (object action in list)
		{
			verbs.Add((int)_verb!.GetValue(action)!);
		}
		(int row, double prob)? best = null;
		foreach (JsonNode? node in rows)
		{
			if (node is not JsonObject row || row["row"] is null || row["prob"] is null)
			{
				continue;
			}
			if (row["banned"] is JsonValue banned && banned.TryGetValue<bool>(out bool isBanned) && isBanned)
			{
				continue;
			}
			int index = (int)row["row"]!;
			if (index < 0 || index >= verbs.Count || verbs[index] != VerbTravel)
			{
				continue;
			}
			double prob = (double)row["prob"]!;
			if (best == null || prob > best.Value.prob)
			{
				best = (index, prob);
			}
		}
		// Set() 每次推理后会被调一次，之后每 400ms 还会为刷新位置重复调用，所以结果没变就不重复记
		if (best.HasValue && best != _lastLogged)
		{
			_lastLogged = best;
			ModLog.Info($"选路推荐：第 {best.Value.row} 行，概率 {best.Value.prob:P1}");
		}
		else if (!best.HasValue && _lastLogged != null)
		{
			_lastLogged = null;
		}
		return best;
	}
}
