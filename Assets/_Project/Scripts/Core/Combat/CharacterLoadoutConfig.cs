using UnityEngine;

namespace Project.Core.Combat
{
    /// <summary>
    /// 角色職業原型識別枚舉
    /// </summary>
    public enum CharacterClassType : byte
    {
        FistVrawler = 0,    // 拳打角色
        KickStriker = 1,    // 腳踢角色
    }
    
    /// <summary>
    /// 單一角色的完整「招式組與基礎數值」配置資產
    /// </summary>
    [CreateAssetMenu(fileName = "Loadout_New", menuName = "Project/Combat/Character Loadout")]
    public sealed class CharacterLoadoutConfig : ScriptableObject
    {
        [Header("職業識別與基礎面板")]
        public CharacterClassType classType = CharacterClassType.FistVrawler;
        public string displayName = "拳擊進戰";
        [Min(1f)] public float baseAttackPower = 100f;

        [Header("普攻 4 段起手（由 NextComboSkill 串接 N1 -> N2 -> N3 -> N4 重擊）")]
        public SkillConfig basicAttackStart;

        [Header("E 鍵：特殊技 1（拳系：震地 ／ 腿系：烈風掃踢）")]
        public SkillConfig skill1;

        [Header("Q 鍵：特殊技 2（拳系：三步防卡牆瞬移 ／ 腿系：旋風連環踢多段 AoE）")]
        public SkillConfig skill2;

        [Header("R 鍵：EX 強化技（拳系：EX 強化重拳 ／ 腿系：EX 隕落飛踢）")]
        public SkillConfig exSpecialSkill;
    }
}