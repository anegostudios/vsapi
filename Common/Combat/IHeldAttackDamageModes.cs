namespace Vintagestory.API.Common
{
    public interface IHeldAttackDamageModes
    {
        HeldAttackDamageMode? GetDamageMode(ItemStack stack);
        float GetAttackPower(ItemStack stack, EnumDamageType damageType);

        static float? GetCommittedAttackPower(ItemStack? stack, EnumDamageType? damageType)
        {
            if (stack == null || !damageType.HasValue) return null;
            return stack.Collectible.GetCollectibleInterface<IHeldAttackDamageModes>()?.GetAttackPower(stack, damageType.Value);
        }
    }

    public class HeldAttackDamageMode(EnumDamageType damageType, float attackPowerMultiplier, string? heldRightReadyAnimation, string? heldTpHitAnimation, string[]? heldTpHitCombo, string[]? heldTpHitComboHigh, string[]? heldTpHitComboMid, string[]? heldTpHitComboLow)
    {
        public EnumDamageType DamageType { get; } = damageType;
        public float AttackPowerMultiplier { get; } = attackPowerMultiplier;
        public string? HeldRightReadyAnimation { get; } = heldRightReadyAnimation;
        public string? HeldTpHitAnimation { get; } = heldTpHitAnimation;
        public string[]? HeldTpHitCombo { get; } = heldTpHitCombo;
        public string[]? HeldTpHitComboHigh { get; } = heldTpHitComboHigh;
        public string[]? HeldTpHitComboMid { get; } = heldTpHitComboMid;
        public string[]? HeldTpHitComboLow { get; } = heldTpHitComboLow;
    }
}
