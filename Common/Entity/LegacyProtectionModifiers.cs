using System;
using System.Text;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace Vintagestory.API.Common;

public class LegacyProtectionModifiers : IProtectionModifiers
{
    public float RelativeProtection { get; set; } = 0;
    public float[]? PerTierRelativeProtectionLoss { get; set; } = null;
    public float FlatDamageReduction { get; set; } = 0;
    public float[]? PerTierFlatDamageReductionLoss { get; set; } = null;
    public int ProtectionTier { get; set; } = 0;
    public bool HighDamageTierResistant { get; set; } = false;


    public void Apply(ref float damage, out int durabilityLoss, EntityAgent receiver, DamageSource damageStats)
    {
        int weaponTier = damageStats.DamageTier;
        float flatDmgProt = FlatDamageReduction;
        float percentProt = RelativeProtection;

        if (PerTierFlatDamageReductionLoss?.Length == 2 && PerTierRelativeProtectionLoss?.Length == 2)
        {
            for (int tier = 1; tier <= weaponTier; tier++)
            {
                bool aboveTier = tier > ProtectionTier;

                float flatLoss = aboveTier ? PerTierFlatDamageReductionLoss[1] : PerTierFlatDamageReductionLoss[0];
                float percLoss = aboveTier ? PerTierRelativeProtectionLoss[1] : PerTierRelativeProtectionLoss[0];

                if (aboveTier && HighDamageTierResistant)
                {
                    flatLoss /= 2;
                    percLoss /= 2;
                }

                flatDmgProt -= flatLoss;
                percentProt *= 1 - percLoss;
            }
        }

        float durabilityLossFloat = 0.5f + damage * Math.Max(0.5f, (weaponTier - ProtectionTier) * 3);
        durabilityLoss = GameMath.RoundRandom(receiver.Api.World.Rand, durabilityLossFloat);

        damage = Math.Max(0, damage - flatDmgProt);
        damage *= 1 - Math.Max(0, percentProt);
    }

    public void GetDescription(StringBuilder description, ICoreAPI api, bool broken = false, bool header = true, string? indentation = null)
    {
        if (FlatDamageReduction != 0)
        {
            description.AppendLine(indentation + Lang.Get("Flat damage reduction: {0} hp", FlatDamageReduction));
        }

        if (RelativeProtection != 0)
        {
            description.AppendLine(indentation + Lang.Get("Percent protection: {0}%", (int)(100 * RelativeProtection)));
        }

        description.AppendLine(indentation + Lang.Get("Protection tier: {0}", (int)(ProtectionTier)));

        if (HighDamageTierResistant == true)
        {
            description.AppendLine(indentation + "<font color=\"#86aad0\">" + Lang.Get("High damage tier resistant") + "</font> " + Lang.Get("When damaged by a higher tier attack, the loss of protection is only half as much."));
        }
    }
}
