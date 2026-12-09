using HarmonyLib;

namespace Godhome;

/// <summary>
/// [Godhome] 万神殿连战里不让生命血敌人回血（0.13.2，B 站评论：“赞戈这种没必要放吧，某些配置完全没法打”）。
/// 生质异化的赞戈（Blue Assistant，Crawl_10）身上的 LifebloodState：0.75 秒没挨打就回 25 血，血量 1000（反编译 LifebloodState.Update，
/// TakeDamage 把计时清零）。原版打法是伤害压过回血（或者用抽取把血上限压低，BlueAssistantBloodCount）；
/// 万神殿里开着织针束缚（织针回到最低级）、配装又要连战带着走，伤害压不过回血，就打不过去。
/// 只在万神殿连战的战斗里（State 是 Fight / Won）跳过回血；单场雕像照原版（雕像战没有束缚，配装自己挑）。
/// </summary>
[HarmonyPatch(typeof(LifebloodState), "Update")]
internal static class PantheonRegenPatch
{
    private static int loggedFight = -1;

    private static bool Prefix(LifebloodState __instance)
    {
        ModeController? mc = ModeController.Instance;
        if (mc == null || mc.Run == null || mc.State is not (LoomState.Fight or LoomState.Won))
        {
            return true;
        }
        if (loggedFight != mc.FightSerial)
        {
            loggedFight = mc.FightSerial;
            GodhomePlugin.Log.LogInfo($"[Godhome] 万神殿里生命血敌人不回血 / no lifeblood regen in pantheon fights: {__instance.name}（{mc.CurrentBoss?.Id}）");
        }
        return false;
    }
}
