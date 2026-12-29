using System;
using HutongGames.PlayMaker;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    // 插在位移、朝向、动画动作前。只换具体动作的目标，不写多个动作共用的 $Hero 变量。
    internal sealed class HeroTarget : FsmStateAction
    {
        private readonly FsmOwnerDefault original;
        private readonly Action<FsmOwnerDefault> select;
        private readonly FsmString? clip;

        internal HeroTarget(FsmOwnerDefault original, Action<FsmOwnerDefault> select, FsmString? clip = null)
        {
            this.original = original;
            this.select = select;
            this.clip = clip;
        }

        public override void OnEnter()
        {
            // 可在大厅切换角色。每次进状态再选目标，保留原本的变量引用，避免影响切回大黄蜂后的交互。
            MonoBehaviour? knight = ActiveHero;
            bool useKnight = knight != null && (clip == null || !string.IsNullOrEmpty(clip.Value)
                && knight.TryGetComponent(out tk2dSpriteAnimator animator) && animator.GetClipByName(clip.Value) != null);
            select(useKnight
                ? new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.SpecifyGameObject, GameObject = knight!.gameObject }
                : original);
            Finish();
        }
    }
}
