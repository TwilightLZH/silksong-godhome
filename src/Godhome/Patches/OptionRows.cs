using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TeamCherry.Localization;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Godhome;

/// <summary>
/// [Godhome] 游戏设置界面里加的一行：“声音”里的“神居战斗音乐”（0.12.6，Audio.BossMusic，见 GodhomeMusic），
/// “游戏”里的“第三种束缚”（0.14.0，Gameplay.ThirdBinding，见 Bindings）。
/// 照原版样式：复制同一界面里原版的一行（同样的字体、左右箭头、选中光标、说明文字、音效、取消键），只换文字和读写的设置，
/// 放在它下面，下面的东西往下挪一行。设置值存在 BepInEx 配置里（游戏自己的设置文件不认识它）；那个界面的“恢复默认”也把它恢复成默认。
/// 行在第一次打开音频或游戏界面时搭（UIManager.GoToAudioMenu / GoToGameOptionsMenu 之前，两行一起搭）；UIManager 换了就重搭。
/// 搭不出来只记日志，界面照原样。
/// </summary>
internal sealed class NativeOptionRow
{
    internal enum Menu
    {
        Audio,
        Game,
    }

    /// <summary>“神居战斗音乐：神居 / 全部 / 原版”，复制“玩家语音”那一行。</summary>
    internal static readonly NativeOptionRow Music = new(
        Menu.Audio, (MenuSetting.MenuSettingType)7301, "Godhome Battle Music Option", "GodhomeBattleMusicOption",
        "MUSIC_OPTION", "MUSIC_OPTION_DESC", new[] { "MUSIC_OPTION_GODHOME", "MUSIC_OPTION_ALL", "MUSIC_OPTION_ORIGINAL" },
        "Audio.BossMusic",
        () => (int)GodhomeConfig.BossMusic.Value,
        i => GodhomeConfig.BossMusic.Value = (BossMusicMode)i,
        () => GodhomeConfig.BossMusic.Value = (BossMusicMode)GodhomeConfig.BossMusic.DefaultValue);

    /// <summary>“第三种束缚：工具 / 纹章”，复制“游戏”界面里最下面那一行开关。</summary>
    internal static readonly NativeOptionRow ThirdBinding = new(
        Menu.Game, (MenuSetting.MenuSettingType)7302, "Godhome Third Binding Option", "GodhomeThirdBindingOption",
        "BINDING_OPTION", "BINDING_OPTION_DESC", new[] { "BINDING_OPTION_TOOLS", "BINDING_OPTION_CREST" },
        "Gameplay.ThirdBinding",
        () => (int)GodhomeConfig.ThirdBinding.Value,
        i => GodhomeConfig.ThirdBinding.Value = (ThirdBindingMode)i,
        () => GodhomeConfig.ThirdBinding.Value = (ThirdBindingMode)GodhomeConfig.ThirdBinding.DefaultValue);

    internal static readonly NativeOptionRow[] All = { Music, ThirdBinding };

    private readonly Menu menu;
    private readonly string rowName;
    private readonly string optionName;
    private readonly string labelKey;
    private readonly string descKey;
    private readonly string[] valueKeys;
    private readonly string configName;
    private readonly Func<int> read;
    private readonly Action<int> write;
    private readonly Action reset;

    /// <summary>给复制出来的 MenuSetting 一个游戏没用到的类型：游戏自己的 switch 都不认，读写只走下面的补丁。</summary>
    internal readonly MenuSetting.MenuSettingType Type;

    private MenuOptionHorizontal? row;
    private string lastFailure = "";
    private readonly List<(Text Target, string Key)> fallbackTexts = new();

    private NativeOptionRow(Menu menu, MenuSetting.MenuSettingType type, string rowName, string optionName, string labelKey, string descKey,
        string[] valueKeys, string configName, Func<int> read, Action<int> write, Action reset)
    {
        this.menu = menu;
        Type = type;
        this.rowName = rowName;
        this.optionName = optionName;
        this.labelKey = labelKey;
        this.descKey = descKey;
        this.valueKeys = valueKeys;
        this.configName = configName;
        this.read = read;
        this.write = write;
        this.reset = reset;
    }

    /// <summary>搭好的那一行（调试检查用）；还没搭或 UIManager 换了是 null。</summary>
    internal MenuOptionHorizontal? Row => row;

    internal Menu Screen => menu;

    internal int ValueCount => valueKeys.Length;

    /// <summary>现在的设置值（选项的序号）。</summary>
    internal int Value => Mathf.Clamp(read(), 0, valueKeys.Length - 1);

    private static readonly AccessTools.FieldRef<AutoLocalizeTextUI, Text> LocalizedField =
        AccessTools.FieldRefAccess<AutoLocalizeTextUI, Text>("textField");

    // 旧版序列化留下的表名、键：AutoLocalizeTextUI.Awake 看到它们不空就会拿来覆盖 Text，复制品醒来前清掉。
    private static readonly AccessTools.FieldRef<AutoLocalizeTextUI, string> LegacySheet =
        AccessTools.FieldRefAccess<AutoLocalizeTextUI, string>("sheetTitle");

    private static readonly AccessTools.FieldRef<AutoLocalizeTextUI, string> LegacyKey =
        AccessTools.FieldRefAccess<AutoLocalizeTextUI, string>("textKey");

    internal static NativeOptionRow? Find(MenuSetting.MenuSettingType type) => All.FirstOrDefault(r => r.Type == type);

    /// <summary>打开音频或游戏界面之前（UIManager.GoToAudioMenu / GoToGameOptionsMenu 的前缀）：还没有的行都搭上。</summary>
    internal static void BeforeMenu(UIManager ui)
    {
        foreach (NativeOptionRow r in All)
        {
            try
            {
                r.Ensure(ui);
            }
            catch (Exception e)
            {
                r.Failed($"搭不出来 / build failed: {e}");
            }
        }
    }

    /// <summary>界面从设置读值（MenuSetting.RefreshValueFromGameSettings）。</summary>
    internal void Refresh(MenuSetting set)
    {
        if (set.optionList != null)
        {
            set.optionList.SetOptionTo(Value);
        }
    }

    /// <summary>玩家左右切换（MenuSetting.UpdateSetting）。</summary>
    internal void Write(int settingIndex)
    {
        if (settingIndex < 0 || settingIndex >= valueKeys.Length || settingIndex == Value)
        {
            return;
        }
        write(settingIndex);
        GodhomePlugin.Log.LogInfo($"[Godhome] 设置 / setting {configName}: {L.Get(valueKeys[settingIndex])}（{settingIndex}）");
    }

    /// <summary>界面的“恢复默认”之后（UIManager.DefaultAudioMenuSettings / DefaultGameMenuSettings 的后缀）。</summary>
    internal static void AfterDefaults(Menu which)
    {
        foreach (NativeOptionRow r in All.Where(x => x.menu == which))
        {
            try
            {
                r.reset();
                if (r.row != null)
                {
                    r.row.RefreshMenuControls();
                }
            }
            catch (Exception e)
            {
                GodhomePlugin.Log.LogWarning($"[Godhome] {r.configName} 恢复默认出错 / resetting failed: {e.Message}");
            }
        }
    }

    private void Failed(string why)
    {
        if (why != lastFailure)
        {
            lastFailure = why;
            GodhomePlugin.Log.LogWarning($"[Godhome] 设置界面里的“{L.Get(labelKey)}” / the option row {rowName}: {why}（改 BepInEx 配置 {configName} 也行 / the BepInEx config {configName} works too）");
        }
    }

    private void Ensure(UIManager ui)
    {
        MenuScreen? screen = menu == Menu.Audio ? ui.audioMenuScreen : ui.gameOptionsMenuScreen;
        MenuSetting? tpl = screen != null ? Template(ui, screen) : null;
        MenuOptionHorizontal? tplOpt = tpl != null ? tpl.optionList : null;
        if (screen == null || tpl == null || tplOpt == null)
        {
            Failed($"找不到{menu}界面或可以照着复制的那一行 / {menu} menu or template row not found (screen={screen != null} template={tpl != null} option={tplOpt != null})");
            return;
        }
        if (row != null && row.transform.IsChildOf(screen.transform))
        {
            RefreshFallbackTexts();
            return;
        }
        row = null;
        fallbackTexts.Clear();
        Transform tplRow = RowRoot(tplOpt.transform, screen.transform);
        GameObject go = Object.Instantiate(tplRow.gameObject, tplRow.parent, false);
        MenuOptionHorizontal? opt = null;
        string texts;
        try
        {
            go.name = rowName;
            go.transform.SetSiblingIndex(tplRow.GetSiblingIndex() + 1);
            opt = go.GetComponentsInChildren<MenuOptionHorizontal>(true).FirstOrDefault()
                ?? throw new InvalidOperationException("复制品里没有选项组件 / no option in the copy");
            SetUpOption(opt, go.transform);
            texts = SetUpTexts(opt, go.transform);
        }
        catch
        {
            // 到这里只改过复制品（和给它复制的那块说明）：整个删掉，界面照原样。
            if (opt != null && opt.descriptionText != null && !opt.descriptionText.transform.IsChildOf(go.transform)
                && opt.descriptionText.name == rowName + " Description")
            {
                Object.Destroy(opt.descriptionText.gameObject);
            }
            Object.Destroy(go);
            throw;
        }
        // 从这里起要改导航和别的行的位置：先记下这一行，后面哪步出错也不删它、不重搭（Codex 审查：删掉会留下指向空物体的导航，
        // 重搭会把下面的行再挪一次）。出错就记日志，界面上这一行还在，只是可能连不上导航或位置不对。
        row = opt;
        string nav = Link(screen, tplOpt, opt);
        string layout = Place(tplRow, go.transform, screen.transform);
        lastFailure = "";
        GodhomePlugin.Log.LogInfo($"[Godhome] {menu} 设置加了“{L.Get(labelKey)}” / added the option row {rowName}: 照 {PathOf(tplRow)} 复制；{texts}；{nav}；{layout}");
        if (GodhomeConfig.DebugMode.Value)
        {
            // 调试：把界面结构写下来，对照原版检查位置、文字。写不了只记日志。
            try
            {
                string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "Godhome");
                System.IO.Directory.CreateDirectory(dir);
                string file = menu == Menu.Audio ? "ui-dump-audio.txt" : "ui-dump-game.txt";
                GodhomePlugin.Log.LogInfo("[Godhome] 界面结构 / UI dump: " + UiDump.Write(System.IO.Path.Combine(dir, file)));
            }
            catch (Exception e)
            {
                GodhomePlugin.Log.LogWarning($"[Godhome] 写界面结构出错 / UI dump failed: {e.Message}");
            }
        }
    }

    /// <summary>
    /// 照着复制的那一行。音频：“玩家语音”。游戏：几行原版开关里，这台机器上显示着的、按菜单顺序排在最后的那一行
    /// （不同平台显示的行不一样，例如 Switch 的帧率上限只在 Switch 上有）。
    /// </summary>
    private static MenuSetting? Template(UIManager ui, MenuScreen screen)
    {
        if (screen == ui.audioMenuScreen)
        {
            return ui.playerVoiceSetting;
        }
        var shown = new[] { ui.backerCreditsSetting, ui.nativeAchievementsSetting, ui.controllerRumbleSetting, ui.cameraShakeSetting, ui.hudSetting }
            .Where(s => s != null && s.optionList != null && s.optionList.transform.IsChildOf(screen.transform)
                && Shown(s.optionList.transform, screen.transform))
            .ToList();
        if (shown.Count == 0)
        {
            return null;
        }
        MenuSetting best = shown[shown.Count - 1];
        int bestAt = -1;
        foreach (MenuSetting s in shown)
        {
            int at = ListIndex(screen, s.optionList);
            if (at > bestAt)
            {
                bestAt = at;
                best = s;
            }
        }
        return best;
    }

    /// <summary>从 t 往上到 screen（不含）都是自己打开着的（界面本身这时可能还没显示）。</summary>
    private static bool Shown(Transform t, Transform screen)
    {
        for (Transform? x = t; x != null && x != screen; x = x.parent)
        {
            if (!x.gameObject.activeSelf)
            {
                return false;
            }
        }
        return true;
    }

    private static int ListIndex(MenuScreen screen, Selectable s)
    {
        foreach (MenuButtonList list in screen.GetComponentsInChildren<MenuButtonList>(true).Concat(screen.GetComponentsInParent<MenuButtonList>(true)))
        {
            if (AccessTools.Field(typeof(MenuButtonList), "entries")?.GetValue(list) is not Array entries)
            {
                continue;
            }
            var selectable = AccessTools.Field(entries.GetType().GetElementType()!, "selectable");
            for (int i = 0; i < entries.Length; i++)
            {
                if (ReferenceEquals(selectable.GetValue(entries.GetValue(i)), s))
                {
                    return i;
                }
            }
        }
        return -1;
    }

    /// <summary>选项所在的那一行：从选项往上找，到再往上就会包进别的可选项为止（标签、说明可能和选项分开挂在行下面）。</summary>
    private static Transform RowRoot(Transform option, Transform screen)
    {
        Transform t = option;
        while (t.parent != null && t.parent != screen && t.parent.GetComponentsInChildren<Selectable>(true).Length == 1)
        {
            t = t.parent;
        }
        return t;
    }

    private void SetUpOption(MenuOptionHorizontal opt, Transform root)
    {
        // 读写设置的 MenuSetting 要是复制品自己的；原版那一行的 MenuSetting 不在这一行里的话就自己加一个，绝不碰原来那个。
        MenuSetting? set = opt.menuSetting;
        if (set == null || !set.transform.IsChildOf(root))
        {
            set = opt.GetComponent<MenuSetting>();
            if (set == null || !set.transform.IsChildOf(root))
            {
                set = opt.gameObject.AddComponent<MenuSetting>();
            }
        }
        set.settingType = Type;
        if (opt.transform != root)
        {
            // 复制品里的选项物体还叫原版的名字：改个名，免得按名字找原版那一行的找到这一行。
            opt.gameObject.name = optionName;
        }
        set.optionList = opt;
        opt.menuSetting = set;
        opt.optionList = valueKeys.ToArray();
        opt.localizeText = true;
        opt.sheetTitle = L.Sheet;
        opt.selectedOptionIndex = Value;
        // 滚动即生效（和“玩家语音”一样），不要“应用”按钮。
        opt.applySettingOn = MenuOptionHorizontal.ApplyOnType.Scroll;
        opt.applyButton = null;
        Traverse.Create(opt).Field("hasApplyButton").SetValue(false);
        if (opt.refreshListOnChange != null && !opt.refreshListOnChange.transform.IsChildOf(root))
        {
            // 原来那行改了会让列表重排；我们这行不影响别的行。
            opt.refreshListOnChange = null;
        }
    }

    /// <summary>换文字：标签、说明（说明如果是整个界面共用的一块，复制一块给这一行）。返回给日志看的说明。</summary>
    private string SetUpTexts(MenuOptionHorizontal opt, Transform root)
    {
        var notes = new List<string>();
        Transform? desc = null;
        if (opt.descriptionText != null)
        {
            Animator d = opt.descriptionText;
            if (!d.transform.IsChildOf(root))
            {
                GameObject copy = Object.Instantiate(d.gameObject, d.transform.parent, false);
                copy.name = rowName + " Description";
                opt.descriptionText = copy.GetComponent<Animator>();
                notes.Add($"说明是共用的 {d.name}，复制了一块 / shared description copied");
            }
            desc = opt.descriptionText.transform;
            notes.Add($"说明 / description: {Localize(desc, null, descKey, opt.optionText)} 处");
        }
        notes.Add($"标签 / label: {Localize(root, desc, labelKey, opt.optionText)} 处");
        return string.Join("，", notes);
    }

    /// <summary>
    /// 把 under 下面（跳过 skip 下面、跳过选项本身的文字）的文字换成我们的键：有 AutoLocalizeTextUI 就改它的表和键（换语言时游戏自己刷新），
    /// 没有就直接写字。返回改了几处。
    /// </summary>
    private int Localize(Transform under, Transform? skip, string key, Text? optionText)
    {
        int n = 0;
        var done = new HashSet<Text>();
        foreach (AutoLocalizeTextUI a in under.GetComponentsInChildren<AutoLocalizeTextUI>(true))
        {
            if (skip != null && a.transform.IsChildOf(skip))
            {
                continue;
            }
            Text field = LocalizedField(a);
            if (field != null && field == optionText)
            {
                continue;
            }
            LegacySheet(a) = "";
            LegacyKey(a) = "";
            a.Text = new LocalisedString(L.Sheet, key);
            if (field != null)
            {
                done.Add(field);
            }
            n++;
        }
        if (n > 0)
        {
            return n;
        }
        foreach (Text t in under.GetComponentsInChildren<Text>(true))
        {
            if ((skip != null && t.transform.IsChildOf(skip)) || t == optionText || done.Contains(t))
            {
                continue;
            }
            t.text = L.Get(key);
            fallbackTexts.Add((t, key));
            n++;
        }
        return n;
    }

    private void RefreshFallbackTexts()
    {
        for (int i = fallbackTexts.Count - 1; i >= 0; i--)
        {
            (Text t, string key) = fallbackTexts[i];
            if (t == null)
            {
                fallbackTexts.RemoveAt(i);
                continue;
            }
            t.text = L.Get(key);
        }
    }

    /// <summary>上下键导航：界面有 MenuButtonList 就把这一行插进它的列表（游戏自己连上下），没有就手动连在原版那一行下面。</summary>
    private static string Link(MenuScreen screen, MenuOptionHorizontal after, MenuOptionHorizontal ours)
    {
        foreach (MenuButtonList list in screen.GetComponentsInChildren<MenuButtonList>(true).Concat(screen.GetComponentsInParent<MenuButtonList>(true)))
        {
            var field = AccessTools.Field(typeof(MenuButtonList), "entries");
            if (field?.GetValue(list) is not Array entries)
            {
                continue;
            }
            Type entryType = entries.GetType().GetElementType()!;
            var selectable = AccessTools.Field(entryType, "selectable");
            int at = -1;
            for (int i = 0; i < entries.Length; i++)
            {
                if (ReferenceEquals(selectable.GetValue(entries.GetValue(i)), after))
                {
                    at = i;
                    break;
                }
            }
            if (at < 0)
            {
                continue;
            }
            object entry = Activator.CreateInstance(entryType, true)!;
            selectable.SetValue(entry, ours);
            Array grown = Array.CreateInstance(entryType, entries.Length + 1);
            for (int i = 0, j = 0; i < grown.Length; i++)
            {
                grown.SetValue(i == at + 1 ? entry : entries.GetValue(j++), i);
            }
            field.SetValue(list, grown);
            list.SetupActive();
            return $"插进菜单列表 {list.name} 第 {at + 2} 项 / inserted into the menu list";
        }
        Selectable? down = after.navigation.selectOnDown;
        MenuClone.Link(ours, after, down);
        Navigation n = after.navigation;
        n.mode = Navigation.Mode.Explicit;
        n.selectOnDown = ours;
        after.navigation = n;
        if (down != null)
        {
            Navigation dn = down.navigation;
            dn.mode = Navigation.Mode.Explicit;
            dn.selectOnUp = ours;
            down.navigation = dn;
        }
        return $"手动连在 {after.name} 下面 / linked under {after.name} (下 / down: {(down != null ? down.name : "-")})";
    }

    /// <summary>
    /// 位置：父物体有布局组件就交给它（已经排在原版那一行后面）。没有就放在原版那一行下面一行（行距取它和上面一行的距离），
    /// 同一层里在它下面的东西（同样的锚点）往下挪一行；再往上几层里排在这一块下面的（例如“恢复默认”“返回”按钮）也挪。
    /// </summary>
    private static string Place(Transform tplRow, Transform ours, Transform screen)
    {
        if (tplRow.parent != null && tplRow.parent.GetComponent<LayoutGroup>() != null)
        {
            LayoutRebuilder.MarkLayoutForRebuild((RectTransform)tplRow.parent);
            return $"父物体 {tplRow.parent.name} 自己排版 / parent layout group";
        }
        if (tplRow is not RectTransform tpl || ours is not RectTransform rt)
        {
            return "不是界面物体，没挪 / not a RectTransform, not moved";
        }
        float step = RowStep(tpl);
        rt.anchoredPosition = tpl.anchoredPosition - new Vector2(0f, step);
        int moved = 0;
        Transform level = tplRow;
        float levelY = tpl.anchoredPosition.y;
        while (level.parent != null && level != screen)
        {
            foreach (Transform s in level.parent)
            {
                if (s == level || s == ours || s is not RectTransform sr || level is not RectTransform lr)
                {
                    continue;
                }
                if (sr.anchorMin == lr.anchorMin && sr.anchorMax == lr.anchorMax && sr.anchoredPosition.y < levelY - 1f)
                {
                    sr.anchoredPosition -= new Vector2(0f, step);
                    moved++;
                }
            }
            level = level.parent;
            levelY = level is RectTransform up ? up.anchoredPosition.y : 0f;
            if (level == screen)
            {
                break;
            }
        }
        return $"行距 / row step {step:0.#}，往下挪了 {moved} 个 / moved {moved} below";
    }

    /// <summary>行距：同一层里紧挨在上面、带可选项的那一行到它的距离；找不到就用它自己的高度。</summary>
    private static float RowStep(RectTransform tpl)
    {
        float best = float.MaxValue;
        foreach (Transform s in tpl.parent)
        {
            if (s == tpl || s is not RectTransform sr || sr.anchorMin != tpl.anchorMin || sr.anchorMax != tpl.anchorMax
                || s.GetComponentInChildren<Selectable>(true) == null)
            {
                continue;
            }
            float d = sr.anchoredPosition.y - tpl.anchoredPosition.y;
            if (d > 1f && d < best)
            {
                best = d;
            }
        }
        if (best < float.MaxValue)
        {
            return best;
        }
        return tpl.rect.height > 1f ? tpl.rect.height : 60f;
    }

    private static string PathOf(Transform t)
    {
        string p = t.name;
        for (Transform? x = t.parent; x != null && p.Count(c => c == '/') < 3; x = x.parent)
        {
            p = x.name + "/" + p;
        }
        return p;
    }
}

[HarmonyPatch(typeof(UIManager), nameof(UIManager.GoToAudioMenu))]
internal static class AudioMenuOpenPatch
{
    private static void Prefix(UIManager __instance) => NativeOptionRow.BeforeMenu(__instance);
}

[HarmonyPatch(typeof(UIManager), nameof(UIManager.GoToGameOptionsMenu))]
internal static class GameMenuOpenPatch
{
    private static void Prefix(UIManager __instance) => NativeOptionRow.BeforeMenu(__instance);
}

[HarmonyPatch(typeof(UIManager), nameof(UIManager.DefaultAudioMenuSettings))]
internal static class AudioMenuDefaultsPatch
{
    private static void Postfix() => NativeOptionRow.AfterDefaults(NativeOptionRow.Menu.Audio);
}

[HarmonyPatch(typeof(UIManager), nameof(UIManager.DefaultGameMenuSettings))]
internal static class GameMenuDefaultsPatch
{
    private static void Postfix() => NativeOptionRow.AfterDefaults(NativeOptionRow.Menu.Game);
}

/// <summary>我们加的行的 MenuSetting 从 BepInEx 配置读值；别的设置照常。</summary>
[HarmonyPatch(typeof(MenuSetting), nameof(MenuSetting.RefreshValueFromGameSettings))]
internal static class OptionRowRefreshPatch
{
    private static bool Prefix(MenuSetting __instance)
    {
        if (NativeOptionRow.Find(__instance.settingType) is not { } row)
        {
            return true;
        }
        row.Refresh(__instance);
        return false;
    }
}

/// <summary>我们加的行的 MenuSetting 写进 BepInEx 配置；别的设置照常。</summary>
[HarmonyPatch(typeof(MenuSetting), nameof(MenuSetting.UpdateSetting))]
internal static class OptionRowUpdatePatch
{
    private static bool Prefix(MenuSetting __instance, int settingIndex)
    {
        if (NativeOptionRow.Find(__instance.settingType) is not { } row)
        {
            return true;
        }
        row.Write(settingIndex);
        return false;
    }
}
