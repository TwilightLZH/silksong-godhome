using HarmonyLib;

namespace Godhome;

/// <summary>
/// [Godhome] 难度档也管“特殊伤害”。
/// 前作的难度只在 HeroController.TakeDamage 里算（BossSceneController.BossLevel：1 伤害 ×2，2 改成 9999），本作原代码照搬了这一处。
/// 本作有些 Boss 招式不走 TakeDamage：FSM 直接调 TakeQuickDamage（失落的蕾丝抓住连砍、十字斩，魅影没格挡住的刺穿等）、
/// TakeChompDamage、TakeFrostDamage，还有伤害标记（ApplyTagDamage）。它们都进 DoSpecialDamage 直接扣血，原代码不看 BossLevel，
/// 所以重织、断丝下这些招还是只扣原来的血。这里照 TakeDamage 的同一条规则补上，位置也一样（在荆棘工具等加成之前）。
/// 只在有场地控制器时生效（IsBossScene；本作自己的场景里没有 BossSceneController，只有 Godhome 的战场、温泉建）。
///
/// 0.20.0：这条路有的不发 HeroController.OnTakenDamage（万神殿判无伤挂在它上面），例如生质迪娅的镜片抓取
/// （TakeQuickDamageSimple(3)，Codex 审查）、1.1 的盐伤、激流。调用前后比一下血加蓝血，少了就记这次连战受过伤。
/// </summary>
[HarmonyPatch(typeof(HeroController), "DoSpecialDamage")]
internal static class TierSpecialDamagePatch
{
    private static void Prefix(ref int damageAmount, out int __state)
    {
        PlayerData pd = PlayerData.instance;
        __state = pd != null ? pd.health + pd.healthBlue : -1;
        if (damageAmount <= 0 || !BossSceneController.IsBossScene
            || ModeController.Instance == null || !ModeController.Instance.InMode)
        {
            return;
        }
        switch (BossSceneController.Instance.BossLevel)
        {
            case 1:
                damageAmount *= 2;
                break;
            case 2:
                damageAmount = 9999;
                break;
        }
    }

    private static void Postfix(int __state)
    {
        PlayerData pd = PlayerData.instance;
        if (__state >= 0 && pd != null && pd.health + pd.healthBlue < __state)
        {
            ModeController.Instance?.NoteRunDamage("special damage / 特殊伤害");
        }
    }
}
