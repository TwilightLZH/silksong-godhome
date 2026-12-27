namespace Godhome;

internal static partial class KnightCompat
{
    // Prepatcher 在 PlayerData.GetBool 返回后再调 OnGetBool。KIS 0.7.1 的 HandleGetBool
    // 会拿 Knight.PlayerData 里独有的字段覆盖结果，即使此时操作的是大黄蜂。
    // 让五门门板、出口和温泉左墙也读神居的解锁条件，不往小骑士的存档里写进度。
    private static bool ProgressBoolPrefix(string __0, ref bool __result)
    {
        if (!Installed || !Hk1PlayerData.Handles(__0) || !Hk1PlayerData.TryGet(__0, out bool value))
        {
            return true;
        }
        __result = value;
        return false;
    }

    // KIS 用后缀同步 SetBool，即使 Hk1SetBoolPatch 跳过原方法，后缀仍会执行。
    private static bool ProgressSetBoolPrefix(string __0) => !Installed || !Hk1PlayerData.Handles(__0);
}
