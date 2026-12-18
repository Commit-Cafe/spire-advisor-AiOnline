using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisorAiOnline;

/// <summary>
/// 隐藏 CoopBots 在地图上画的金色路线（MapRouteOverlay.Update，每帧无条件调用，没有原生开关）。
/// CoopBots 的类型在另一个 AssemblyLoadContext 里，走反射；CoopBots 不在时这个补丁不装。
/// </summary>
internal static class RouteOverlayPatch
{
	private static bool _installed;

	/// <returns>true 表示已装好（之前装过也算）。CoopBots 不在时返回 false。</returns>
	internal static bool Install(Harmony harmony)
	{
		if (_installed)
		{
			return true;
		}
		Type? type = AccessTools.TypeByName("CoopBots.MapRouteOverlay");
		MethodInfo? method = (type == null) ? null : AccessTools.Method(type, "Update", new[] { typeof(RunState) });
		if (type == null || method == null)
		{
			return false;
		}
		MethodInfo prefix = typeof(RouteOverlayPatch).GetMethod(nameof(UpdatePrefix), BindingFlags.Static | BindingFlags.NonPublic)
			?? throw new MissingMethodException(nameof(RouteOverlayPatch), nameof(UpdatePrefix));
		harmony.Patch(method, prefix: new HarmonyMethod(prefix));
		_installed = true;
		ModLog.Info($"补丁已安装：prefix CoopBots.MapRouteOverlay.Update <- {nameof(RouteOverlayPatch)}.{nameof(UpdatePrefix)}（hide_route_line={ModConfig.HideRouteLine}）");
		return true;
	}

	private static bool UpdatePrefix()
	{
		return !ModConfig.HideRouteLine;
	}
}
