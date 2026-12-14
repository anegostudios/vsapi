using System;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.API.Common.Entities;

public class PModuleOnGround : PModule
{
    // Time in milliseconds when jumping is blocked, after last jump
    private const long MinimumJumpInterval = 500;
    private const float frameTime = 1 / 60f;
    //Use normal ground grip as the reference to estimate how far it will slide.
    private const double defaultGroundDragFactor = 0.3;

    // Time the player last jumped.
    private long lastJump;

    // Factor motion will be slowed by the ground.
    private double groundDragFactor = (float)defaultGroundDragFactor;

    private float accum;

    // Time the player can walk off an edge before gravity applies.
    private float coyoteTimer;
    // Getting knocked back disables coyote time for a while
    private float knockBackTimer;

    private float knockbackFrictionDuration;

    private double motionDeltaX;
    private double motionDeltaZ;

    public override void Initialize(JsonObject config, Entity entity)
    {
        if (config != null) groundDragFactor = defaultGroundDragFactor * (float)config["groundDragFactor"].AsDouble(1);
    }

    public override bool Applicable(Entity entity, EntityPos pos, EntityControls controls)
    {
        bool onGround = entity.OnGround && !entity.Swimming;

        if (onGround && knockBackTimer <= 0)
        {
            coyoteTimer = 0.15f;
        }

        if (coyoteTimer > 0)
        {
            if (entity.Attributes.GetInt("dmgkb") > 0)
            {
                coyoteTimer = 0;
                knockbackFrictionDuration = entity.WatchedAttributes.GetFloat("kbFrictionDuration");
                knockBackTimer = knockbackFrictionDuration;
                return onGround;    //  Effectively:     return onGround || coyoteTimer > 0;
            }

            return true;
        }

        return onGround;
    }

    public static double EstimateKnockback(Entity entity, double distance, float frictionDuration)
    {
        if (distance == 0) return 0;

        bool clientPhysics = entity is EntityPlayer
            || !entity.IsControlledByServer(entity.GetBehavior<PhysicsBehaviorBase>()?.mountableSupplier);
        float dt = clientPhysics ? frameTime : GlobalConstants.PhysicsFrameTime;
        float groundFrames = dt / frameTime;
        float airDrag = (float)Math.Pow(GlobalConstants.AirDragAlways, dt * 33);
        double normalGroundDrag = 1 - defaultGroundDragFactor;
        double normalDrag = Math.Pow(normalGroundDrag, groundFrames) * airDrag;

        float timeLeft = frictionDuration - dt;
        double motion = 1;
        double motionSum = motion;

        while (timeLeft > dt)
        {
            timeLeft -= dt;
            motion *= isKnockbackGliding(timeLeft, frictionDuration)
                ? airDrag
                : airDrag * Math.Pow(
                    normalGroundDrag + getKnockbackDragAdjustment(defaultGroundDragFactor, timeLeft, frictionDuration),
                    groundFrames);
            motionSum += motion;
        }

        motionSum += motion * normalDrag / (1 - normalDrag);
        return distance / (motionSum * (dt * 60));
    }

    private static bool isKnockbackGliding(float timeLeft, float frictionDuration) => timeLeft > frictionDuration / 2;

    private static double getKnockbackDragAdjustment(double groundDragFactor, float timeLeft, float frictionDuration)
        => groundDragFactor * timeLeft / frictionDuration;

    public override void DoApply(float dt, Entity entity, EntityPos pos, EntityControls controls)
    {
        // Tick coyote time.
        coyoteTimer -= dt;

        if (knockBackTimer > 0)
        {
            knockBackTimer = Math.Max(0, knockBackTimer - dt);
        }

        if (isKnockbackGliding(knockBackTimer, knockbackFrictionDuration))
        {
            return;
        }

        // Get block below's drag - or lack thereof, in the case of ice :)
        Block belowBlock = entity.World.BlockAccessor.GetBlockRaw((int)pos.X, (int)(pos.InternalY - 0.05f), (int)pos.Z);
        float belowBlockDragMultiplier = !entity.FeetInLiquid && belowBlock.IsLiquid() ? 1 : belowBlock.DragMultiplier;

        // Only accumulator in physics modules.
        float accum = Math.Min(1, this.accum + dt);    // Local variable for accum for performance, we set back the field at the end of checks

        // Move by current walk vector (set in AI and by player).
        double multiplier = (entity as EntityAgent).GetWalkSpeedMultiplier(groundDragFactor);
        double walkX = controls.WalkVector.X * multiplier;
        double walkZ = controls.WalkVector.Z * multiplier;
        var motion = pos.Motion;
        double groundDrag = 1 - groundDragFactor;

        if (knockBackTimer > 0f)
        {
            walkX = walkZ = 0;
            groundDrag += getKnockbackDragAdjustment(groundDragFactor, knockBackTimer, knockbackFrictionDuration);
        }

        while (accum > frameTime)                   // radfast 6.2.25: This is always going to be true at least once and likely twice on a server, as frameTime is so small. Therefore in perfomance terms it's OK to get the belowBlock even prior to testing this condition
        {
            accum -= frameTime;

            if (entity.Alive)
            {
                motionDeltaX += (walkX - motionDeltaX) * belowBlockDragMultiplier;     // The value will trend towards walkX, at a rate depending on belowBlockDragMultiplier
                motionDeltaZ += (walkZ - motionDeltaZ) * belowBlockDragMultiplier;     // The value will trend towards walkZ, at a rate depending on belowBlockDragMultiplier

                motion.Add(motionDeltaX, 0, motionDeltaZ);
            }

            // Apply ground drag
            motion.X *= groundDrag;
            motion.Z *= groundDrag;
        }

        this.accum = accum;

        // Only able to jump every 500ms. Only works while on the ground or coyoteTimer still active...
        if (controls.Jump && entity.World.ElapsedMilliseconds - lastJump > MinimumJumpInterval && entity.Alive)
        {
            EntityPlayer entityPlayer = entity as EntityPlayer;

            lastJump = entity.World.ElapsedMilliseconds;

            // Set jump motion to something.
            float jumpHeightMultiplier = MathF.Sqrt(MathF.Max(1f, (entityPlayer?.Stats.GetBlended("jumpHeightMul") ?? 1f)));
            pos.Motion.Y = GlobalConstants.BaseJumpForce * 1 / 60f * jumpHeightMultiplier;

            // Play jump sound.
            IPlayer player = entityPlayer?.World.PlayerByUid(entityPlayer.PlayerUID);
            entity.PlayEntitySound("jump", player);
            entity.OnEntityJump();
        }
    }
}
