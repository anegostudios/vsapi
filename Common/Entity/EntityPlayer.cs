using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.API.Common
{
    public delegate bool CanSpawnNearbyDelegate(EntityProperties type, Vec3d spawnPosition, RuntimeSpawnConditions sc);

    internal enum EnumHeldTpHitAim
    {
        None,
        High,
        Mid,
        Low,
        Sprint
    }

    public class EntityPlayer : EntityHumanoid, IPettable
    {
        /// <summary>
        /// The block position previously selected by the player
        /// </summary>
        public BlockPos PreviousBlockSelection;

        /// <summary>
        /// The block or blocks currently selected by the player
        /// </summary>
        public BlockSelection BlockSelection;

        /// <summary>
        /// The entity or entities selected by the player
        /// </summary>
        public EntitySelection EntitySelection;

        /// <summary>
        /// The reason the player died (if the player did die). Set only by the game server.
        /// </summary>
        public DamageSource DeathReason;

        /// <summary>
        /// The camera position of the player's view. Set only by the game client.
        /// </summary>
        public Vec3d CameraPos = new Vec3d();

        /// <summary>
        /// An offset which can be applied to the camera position to achieve certain special effects or special features, for example Timeswitch feature. Set only by the game client.
        /// </summary>
        public Vec3d CameraPosOffset = new Vec3d();

        /// <summary>
        /// The yaw the player currently wants to walk towards to. Value set by the PlayerPhysics system. Set by the game client and server.
        /// </summary>
        public float WalkYaw;
        /// <summary>
        /// The pitch the player currently wants to move to. Only relevant while swimming. Value set by the PlayerPhysics system. Set by the game client and server.
        /// </summary>
        public float WalkPitch;

        /// <summary>
        /// Set this to hook into the foot step sound creator thingy. Currently used by the armor system to create armor step sounds. Called by the game client and server.
        /// </summary>
        public event Action OnFootStep;

        /// <summary>
        /// Called when the player falls onto the ground. Called by the game client and server.
        /// </summary>
        public event Action<double> OnImpact;

        /// <summary>
        /// Called whenever the game wants to spawn new creatures around the player. Called only by the game server.
        /// </summary>
        public CanSpawnNearbyDelegate OnCanSpawnNearby;

        public EntityTalkUtil talkUtil;
        public AngleConstraint BodyYawLimits;
        public AngleConstraint HeadYawLimits;

        /// <summary>
        /// Used to assist if this EntityPlayer needs to be repartitioned
        /// </summary>
        public List<Entity> entityListForPartitioning;
        /// <summary>
        /// This is not walkspeed per se, it is the walkspeed modifier as a result of armor and other gear.  It corresponds to Stats.GetBlended("walkspeed") and gets updated every tick
        /// </summary>
        public float walkSpeed = 1f;

        long lastInsideSoundTimeFinishTorso;
        long lastInsideSoundTimeFinishLegs;

        public bool IsPerformingMeleeAttack;

        public override float BodyYaw {
            get
            {
                return base.BodyYaw;
            }
            set {
                if (BodyYawLimits != null)
                {
                    var range = GameMath.AngleRadDistance(BodyYawLimits.CenterRad, value);
                    base.BodyYaw = BodyYawLimits.CenterRad + GameMath.Clamp(range, -BodyYawLimits.RangeRad, BodyYawLimits.RangeRad);
                } else
                {
                    base.BodyYaw = value;
                }

            }
        }

        public double LastReviveTotalHours
        {
            get
            {
                if (!WatchedAttributes.attributes.TryGetValue("lastReviveTotalHours", out IAttribute hrsAttr))
                {
                    return -9999;
                }

                return (hrsAttr as DoubleAttribute).value;
            }
            set
            {
                WatchedAttributes.SetDouble("lastReviveTotalHours", value);
            }
        }

        public void UpdatePartitioning()
        {
            var partitionUtil = Api.ModLoader.GetModSystem("Vintagestory.GameContent.EntityPartitioning") as IEntityPartitioning;
            partitionUtil?.RePartitionPlayer(this);
        }

        public override bool StoreWithChunk
        {
            get { return false; }

        }

        /// <summary>
        /// The player's internal Universal ID. Available on the client and the server.
        /// </summary>
        public string PlayerUID
        {
            get { return WatchedAttributes.GetString("playerUID"); }
        }

        /// <summary>
        /// The players right hand contents. Available on the client and the server.
        /// </summary>
        public override ItemSlot RightHandItemSlot => World.PlayerByUid(PlayerUID)?.InventoryManager.ActiveHotbarSlot;

        /// <summary>
        /// The playres left hand contents. Available on the client and the server.
        /// </summary>
        public override ItemSlot LeftHandItemSlot => World.PlayerByUid(PlayerUID)?.InventoryManager.OffhandHotbarSlot;

        bool newSpawnGlow;

        byte[] baseLightHsv;
        public override byte[] LightHsv
        {
            get
            {
                if (Player?.WorldData.CurrentGameMode == EnumGameMode.Spectator) return null;

                byte[] rightHsv = RightHandItemSlot?.Itemstack?.Collectible?.GetLightHsv(World.BlockAccessor, null, RightHandItemSlot.Itemstack);
                byte[] leftHsv = LeftHandItemSlot?.Itemstack?.Collectible?.GetLightHsv(World.BlockAccessor, null, LeftHandItemSlot.Itemstack);

                if ((rightHsv == null || rightHsv[2] == 0) && (leftHsv == null || leftHsv[2] == 0))
                {
                    double hoursAlive = Api.World.Calendar.TotalHours - LastReviveTotalHours;

                    if (hoursAlive < 2f)
                    {
                        newSpawnGlow = true;
                        Properties.Client.GlowLevel = (int)GameMath.Clamp((100 * (2f - hoursAlive)), 0, 255);
                    }

                    if (hoursAlive < 1.5f)
                    {
                        newSpawnGlow = true;
                        return new byte[]
                        {
                            33, 7, (byte)Math.Min(10, (11 * (1.5f - hoursAlive)))
                        };
                    }
                }
                else
                {
                    if (newSpawnGlow) // Don't repeatedly set glowlevel to 0, but only once after our respawn glow expired.
                    {
                        Properties.Client.GlowLevel = 0;
                        newSpawnGlow = false;
                    }
                }

                if (baseLightHsv == null) return ColorUtil.MergeLightHSV(rightHsv, leftHsv);
                if (leftHsv == null) return ColorUtil.MergeLightHSV(rightHsv, baseLightHsv);
                if (rightHsv == null) return ColorUtil.MergeLightHSV(leftHsv, baseLightHsv);

                // If we've reached here then all three possible light sources are non-null, so let's merge the two brightest and ignore the third
                if (leftHsv[2] > rightHsv[2]) return ColorUtil.MergeLightHSV(leftHsv, baseLightHsv[2] > rightHsv[2] ? baseLightHsv : rightHsv);
                else return ColorUtil.MergeLightHSV(rightHsv, baseLightHsv[2] > leftHsv[2] ? baseLightHsv : leftHsv);
            }
            set
            {
                baseLightHsv = value;
            }
        }



        public override bool AlwaysActive
        {
            get { return true; }
        }

        public override bool ShouldDespawn
        {
            get { return false; }
        }

        internal override bool LoadControlsFromServer
        {
            get
            {
                return !(World is IClientWorldAccessor) || ((IClientWorldAccessor)World).Player.Entity.EntityId != EntityId;
            }
        }

        public override bool IsInteractable
        {
            get
            {
                IWorldPlayerData worldData = World?.PlayerByUid(PlayerUID)?.WorldData;
                return worldData?.CurrentGameMode != EnumGameMode.Spectator && worldData?.NoClip != true;
            }
        }

        public override double LadderFixDelta { get { return Properties.SpawnCollisionBox.Y2 - SelectionBox.YSize; } }

        /// <summary>
        /// The base player attached to this EntityPlayer.
        /// </summary>
        public IPlayer Player
        {
            get
            {
                return World?.PlayerByUid(PlayerUID);
            }
        }

        PlayerAnimationManager animManager;
        PlayerAnimationManager selfFpAnimManager;
        bool IsSelf => PlayerUID != null && PlayerUID == (Api as ICoreClientAPI)?.Settings.String["playeruid"];
        public bool selfNowShadowPass;

        public override IAnimationManager AnimManager
        {
            get
            {
                if (Api is ICoreClientAPI capi && IsSelf && capi.Render.CameraType == EnumCameraMode.FirstPerson && !selfNowShadowPass)
                {
                    return selfFpAnimManager;
                }

                return animManager;
            }
            set { }
        }

        public IAnimationManager OtherAnimManager
        {
            get
            {
                var capi = Api as ICoreClientAPI;
                if (IsSelf && capi.Render.CameraType == EnumCameraMode.FirstPerson && !selfNowShadowPass)
                {
                    return animManager;
                }

                return selfFpAnimManager;
            }
        }

        public PlayerAnimationManager TpAnimManager => animManager;
        public PlayerAnimationManager SelfFpAnimManager => selfFpAnimManager;

        public EntityPlayer() : base()
        {
            // For the first person mode (and just for the current client player, not other players), we have animation sets with hands that are detached from the seraph body,
            // which must only run while in first person mode and not while doing the shadow pass.
            // To achieve this, we run two paralell animation managers and flip back and forth between the two as needed
            animManager = new PlayerAnimationManager(this);
            animManager.UseFpAnmations = false;
            animManager.OnAnimationStopped += OnHeldTpHitAnimationStopped;
            selfFpAnimManager = new PlayerAnimationManager(this);
            selfFpAnimManager.OnAnimationStopped += OnHeldTpHitAnimationStopped;

            requirePosesOnServer = true;

            Stats
                .Register("healingeffectivness")
                //.Register("maxhealthMul")
                .Register("maxhealthExtraPoints")
                .Register("walkspeed")
                .Register("hungerrate")
                .Register("rangedWeaponsAcc")
                .Register("rangedWeaponsSpeed")

                .Register("rangedWeaponsDamage")
                .Register("meleeWeaponsDamage")
                .Register("mechanicalsDamage")
                .Register("animalLootDropRate")
                .Register("forageDropRate")
                .Register("wildCropDropRate")

                .Register("vesselContentsDropRate")
                .Register("oreDropRate")
                .Register("rustyGearDropRate")
                .Register("miningSpeedMul")
                .Register("animalSeekingRange")
                .Register("armorDurabilityLoss")
                .Register("armorWalkSpeedAffectedness")
                .Register("bowDrawingStrength")
                .Register("wholeVesselLootChance", EnumStatBlendType.FlatSum)
                .Register("temporalGearTLRepairCost", EnumStatBlendType.FlatSum)
                .Register("animalHarvestingTime")
                .Register("gliderLiftMax")
                .Register("gliderSpeedMax")
                .Register("jumpHeightMul")
            ;
        }

        public override void Initialize(EntityProperties properties, ICoreAPI api, long chunkindex3d)
        {
            controls.StopAllMovement();

            talkUtil = new EntityTalkUtil(api, this, false);

            if (api.Side == EnumAppSide.Client)
            {
                talkUtil.soundName = new AssetLocation("sounds/voice/altoflute");
                talkUtil.idleTalkChance = 0f;
                talkUtil.AddSoundLengthChordDelay = true;
                talkUtil.volumneModifier = 0.8f;
            }

            base.Initialize(properties, api, chunkindex3d);

            if (api.Side == EnumAppSide.Server && !WatchedAttributes.attributes.ContainsKey("lastReviveTotalHours"))
            {
                double hrs = Api.World.Calendar.GetDayLightStrength(Pos.X, Pos.Z) < 0.5 ? Api.World.Calendar.TotalHours : -9999;
                WatchedAttributes.SetDouble("lastReviveTotalHours", hrs);
            }

            if (IsSelf)
            {
                OtherAnimManager.Init(api, this);
            }
        }


        double walkCounter;
        double prevStepHeight;
        int direction = 0;

        public bool PrevFrameCanStandUp;
        public ClimateCondition selfClimateCond;
        float climateCondAccum;

        public override double GetWalkSpeedMultiplier(double groundDragFactor = 0.3)
        {
            double mul = base.GetWalkSpeedMultiplier(groundDragFactor);

            if (Player?.WorldData.CurrentGameMode == EnumGameMode.Creative)
            {
                // For Creative mode players, revert the normal walkspeed modifier from the block the entity is currently standing on/in
                int y1 = (int)(Pos.InternalY - 0.05f);
                int y2 = (int)(Pos.InternalY + 0.01f);
                Block belowBlock = World.BlockAccessor.GetBlockRaw((int)Pos.X, y1, (int)Pos.Z);
                if (FeetInLiquid || !belowBlock.IsLiquid()) mul /= belowBlock.WalkSpeedMultiplier;
                if (y1 != y2 && (FeetInLiquid || !insideBlock.IsLiquid())) mul /= insideBlock.WalkSpeedMultiplier;
            }

            // Apply walk speed modifiers from armor, etc
            mul *= GameMath.Clamp(walkSpeed, 0, 999);


            if (!servercontrols.Sneak && !PrevFrameCanStandUp)
            {
                mul *= GlobalConstants.SneakSpeedMultiplier;
            }

            return mul;
        }

        // This method is called on the client for the own entity player, because some things need to happen every frame
        public void OnSelfBeforeRender(float dt)
        {
            updateEyeHeight(dt);
            HandleSeraphHandAnimations(dt);
        }


        bool tesselating = false;
        public override void OnTesselation(ref Shape entityShape, string shapePathForLogging)
        {
            tesselating = true;

            base.OnTesselation(ref entityShape, shapePathForLogging);

            if (Api?.Side == EnumAppSide.Client)
            {
                AnimManager.HeadController = new PlayerHeadController(AnimManager, this, entityShape);
            }

            if (IsSelf)
            {
                OtherAnimManager.LoadAnimator(World.Api, this, entityShape, OtherAnimManager.Animator?.Animations, true, null, "head");

                if (Api?.Side == EnumAppSide.Client)
                {
                    OtherAnimManager.HeadController = new PlayerHeadController(OtherAnimManager, this, entityShape);
                }
            }
        }

        public override void OnTesselated()
        {
            tesselating = false;
            base.OnTesselated();
        }

        public float HeadBobbingAmplitude { get; set; } = 1;

        private void updateEyeHeight(float dt)
        {
            IPlayer player = World.PlayerByUid(PlayerUID);
            PrevFrameCanStandUp = true;

            if (tesselating) return;

            if (player != null && player?.WorldData?.CurrentGameMode != EnumGameMode.Spectator)
            {
                var controls = MountedOn != null ? MountedOn.Controls : servercontrols;

                PrevFrameCanStandUp = !controls.Sneak && canStandUp();
                bool moving = (controls.TriesToMove && Pos.Motion.LengthSq() > 0.00001) && !controls.NoClip && !controls.DetachedMode;
                bool walking = moving && OnGround;
                double newEyeheight = Properties.EyeHeight;
                double newModelHeight = Properties.CollisionBoxSize.Y;

                if (controls.FloorSitting)
                {
                    newEyeheight *= 0.5f;
                    newModelHeight *= 0.55f;
                }
                else if ((controls.Sneak || !PrevFrameCanStandUp) && !controls.IsClimbing && !controls.IsFlying)
                {
                    newEyeheight *= 0.8f;
                    newModelHeight *= 0.8f;
                }
                else if (!Alive)
                {
                    newEyeheight *= 0.25f;
                    newModelHeight *= 0.25f;
                }

                double diff = (newEyeheight - LocalEyePos.Y) * 5 * dt;
                LocalEyePos.Y = diff > 0 ? Math.Min(LocalEyePos.Y + diff, newEyeheight) : Math.Max(LocalEyePos.Y + diff, newEyeheight);

                diff = (newModelHeight - OriginSelectionBox.Y2) * 5 * dt;
                OriginSelectionBox.Y2 = SelectionBox.Y2 = (float)(diff > 0 ? Math.Min(SelectionBox.Y2 + diff, newModelHeight) : Math.Max(SelectionBox.Y2 + diff, newModelHeight));

                diff = (newModelHeight - OriginCollisionBox.Y2) * 5 * dt;
                OriginCollisionBox.Y2 = CollisionBox.Y2 = (float)(diff > 0 ? Math.Min(CollisionBox.Y2 + diff, newModelHeight) : Math.Max(CollisionBox.Y2 + diff, newModelHeight));

                LocalEyePos.X = 0;
                LocalEyePos.Z = 0;

                bool skipIfpEyePos = false;

                if (MountedOn != null)
                {
                    var anim = MountedOn.SuggestedAnimation;
                    skipIfpEyePos = anim?.Code == "sleep";
                    if (MountedOn.LocalEyePos != null)
                    {
                        LocalEyePos.Set(MountedOn.LocalEyePos);
                    }
                }



                // Immersive fp mode has its own way of setting the eye pos
                // but we still need to run above non-ifp code for the hitbox
                if (player.ImmersiveFpMode && !skipIfpEyePos)
                {
                    secondsDead = Alive ? 0 : secondsDead + dt;
                    updateLocalEyePosImmersiveFpMode(dt);
                }


                double frequency = dt * controls.MovespeedMultiplier * GetWalkSpeedMultiplier(0.3) * (controls.Sprint ? 0.9 : 1.2) * (controls.Sneak ? 1.2f : 1);

                walkCounter = walking ? walkCounter + frequency : 0;
                walkCounter = walkCounter % GameMath.TWOPI;

                double sneakDiv = (controls.Sneak ? 5 : 1.8);

                double amplitude = (FeetInLiquid ? 0.8 : 1 + (controls.Sprint ? 0.07 : 0)) / (3 * sneakDiv) * HeadBobbingAmplitude;
                double offset = -0.2 / sneakDiv;

                double stepHeight = -Math.Max(0, Math.Abs(GameMath.Sin(5.5f * walkCounter) * amplitude) + offset);

                if (World.Side == EnumAppSide.Client)
                {
                    ICoreClientAPI capi = World.Api as ICoreClientAPI;
                    if (capi.Settings.Bool["viewBobbing"] && capi.Render.CameraType == EnumCameraMode.FirstPerson)
                    {
                        LocalEyePos.Y += stepHeight / 3f * dt * 60f;
                    }
                }


                if (moving)
                {
                    bool playingInsideSound = PlayInsideSound(player);

                    if (walking)
                    {
                        if (stepHeight > prevStepHeight)
                        {
                            if (direction == -1)
                            {
                                PlayStepSound(player, playingInsideSound);
                            }
                            direction = 1;
                        }
                        else
                        {
                            direction = -1;
                        }
                    }
                }

                prevStepHeight = stepHeight;
            }
        }

        const int overlapPercentage = 10;    // Hard-coding crime!

        public virtual Block GetInsideTorsoBlockSoundSource(BlockPos tmpPos)
        {
            // We look for a block around the player's torso height, typically leaves are at height 1 above the ground
            return GetNearestBlockSoundSource(tmpPos, +1.1, BlockLayersAccess.Solid, false);
        }

        public virtual Block GetInsideLegsBlockSoundSource(BlockPos tmpPos)
        {
            // We look for a block around the player's mid-leg height, deliberately chosen to be above the height of small ground clutter like loose stones (0.125 height)
            return GetNearestBlockSoundSource(tmpPos, +0.2, BlockLayersAccess.Solid, false);
        }

#nullable enable
        public virtual bool PlayInsideSound(IPlayer player)
        {
            if (Swimming) return false;   // We don't play solid block's inside sounds while swimming

            BlockPos tmpPos = new BlockPos((int)Pos.X, (int)Pos.Y, (int)Pos.Z, Pos.Dimension);
            BlockSelection blockSel = new BlockSelection() { Position = tmpPos, Face = null };

            SoundAttributes? soundinsideTorso = GetInsideTorsoBlockSoundSource(tmpPos)?.GetSounds(Api.World.BlockAccessor, blockSel).Inside;
            SoundAttributes? soundinsideLegs = GetInsideLegsBlockSoundSource(tmpPos)?.GetSounds(Api.World.BlockAccessor, blockSel).Inside;

            bool makingSound = false;
            if (soundinsideTorso != null)
            {
                if (Api.Side == EnumAppSide.Client)
                {
                    long timeNow = Environment.TickCount64;
                    if (timeNow > lastInsideSoundTimeFinishTorso)
                    {
                        float volume = controls.Sneak ? 0.25f : 1f;
                        int duration = PlaySound(player, soundinsideTorso ?? new SoundAttributes(), volume, 1.4);
                        lastInsideSoundTimeFinishTorso = timeNow + duration * (100 - overlapPercentage) / 100;
                    }
                }
                makingSound = true;
            }

            if (soundinsideLegs != null && soundinsideLegs != soundinsideTorso)
            {
                if (Api.Side == EnumAppSide.Client)
                {
                    long timeNow = Environment.TickCount64;
                    if (timeNow > lastInsideSoundTimeFinishLegs)
                    {
                        float volume = controls.Sneak ? 0.35f : 1f;
                        int duration = PlaySound(player, soundinsideLegs ?? new SoundAttributes(), volume, 0.6);
                        lastInsideSoundTimeFinishLegs = timeNow + duration * (100 - overlapPercentage) / 100;
                    }
                }
                makingSound = true;
            }

            return makingSound;
        }

        public virtual void PlayStepSound(IPlayer player, bool playingInsideSound)
        {
            float volume = controls.Sneak ? 0.5f : 1f;

            EntityPos pos = Pos;
            BlockPos tmpPos = new BlockPos((int)pos.X, (int)pos.Y, (int)pos.Z, pos.Dimension);
            BlockSelection blockSel = new BlockSelection() { Position = tmpPos, Face = BlockFacing.UP };

            var soundWalk =
                GetNearestBlockSoundSource(tmpPos, -0.03, BlockLayersAccess.MostSolid, true)?.GetSounds(Api.World.BlockAccessor, blockSel)?.Walk ??
                GetNearestBlockSoundSource(tmpPos, -0.7, BlockLayersAccess.MostSolid, true)?.GetSounds(Api.World.BlockAccessor, blockSel)?.Walk     // When stepping stairs, seraphs is a bit floaty. And for fences we need to peek further down to find the block
            ;

            if (FeetInLiquid)
            {
                tmpPos.Set((int)pos.X, (int)(pos.Y + 0.1f), (int)pos.Z);
                var liquidblockInside = World.BlockAccessor.GetBlock(tmpPos, BlockLayersAccess.Fluid);
                SoundAttributes? soundinsideliquid = liquidblockInside.GetSounds(Api.World.BlockAccessor, blockSel)?.Inside;

                if (soundinsideliquid != null)
                {
                    PlaySound(player, soundinsideliquid ?? new SoundAttributes(), volume, 1);
                }
            }

            if (!Swimming && soundWalk != null)
            {
                PlaySound(player, soundWalk ?? new SoundAttributes(), playingInsideSound ? volume * 0.5f : volume, 0);   // Need to half volume if inside sounds as well
                OnFootStep?.Invoke();
            }
        }

        private int PlaySound(IPlayer player, SoundAttributes sound, float volume, double yOffset)
        {
            bool isSelf = player.PlayerUID == (Api as ICoreClientAPI)?.World.Player?.PlayerUID;
            var srvplayer = player as IServerPlayer; // Don't send the sound to the current player, he plays the sound himself
            double x = 0, y = 0, z = 0;
            int dim = 0;
            if (!isSelf)
            {
                x = Pos.X;
                y = Pos.InternalY + yOffset;
                z = Pos.Z;
                dim = Pos.Dimension;
            }

            return World.PlaySoundAt(sound, x, y, z, dim, srvplayer, volume);
        }
#nullable disable

        public override void OnGameTick(float dt)
        {
            // Update every tick in case this is not current with the stats value for some reason - this will then be accessed multiple times by the locomotors later in the tick
            walkSpeed = Stats.GetBlended("walkspeed");
            if (hitFreezeRemainingMs != null)
            {
                hitFreezeRemainingMs -= dt * 1000;
                if (hitFreezeRemainingMs <= 0) FinishHitFreeze();
            }

            if (World.Side == EnumAppSide.Client)
            {
                talkUtil.OnGameTick(dt);

            } else
            {
                HandleSeraphHandAnimations(dt);
            }

            bool isSelf = (Api as ICoreClientAPI)?.World.Player.PlayerUID == PlayerUID;

            if (Api.Side == EnumAppSide.Server || !isSelf)
            {
                updateEyeHeight(dt);
            }

            if (isSelf)
            {
                alwaysRunIdle = (Api as ICoreClientAPI).Render.CameraType == EnumCameraMode.FirstPerson && !selfNowShadowPass && MountedOn==null;
            }

            climateCondAccum += dt;
            if (isSelf && World.Side == EnumAppSide.Client && climateCondAccum > 0.5f)
            {
                climateCondAccum = 0;
                selfClimateCond = Api.World.BlockAccessor.GetClimateAt(Pos.XYZ.AsBlockPos, EnumGetClimateMode.NowValues);
            }

            World.FrameProfiler.Mark("entityPlayer-ticking");

            if (!PrevFrameCanStandUp && !servercontrols.Sneak)
            {
                // So the sneak animation plays still
                servercontrols.Sneak = true;
                base.OnGameTick(dt);
                servercontrols.Sneak = false;
            } else
            {
                base.OnGameTick(dt);
            }
        }



        Cuboidf tmpCollBox = new Cuboidf();
        Vec3d tmpCollPos = new Vec3d();
        bool holdPosition = false;
        float[] prevAnimModelMatrix;
        float secondsDead;

        void updateLocalEyePosImmersiveFpMode(float dt)
        {
            if (Api.Side == EnumAppSide.Server) return;
            if (AnimManager.Animator == null) return;

            if ((Api as ICoreClientAPI).Render.CameraType != EnumCameraMode.FirstPerson && Alive) return;

            AttachmentPointAndPose apap = AnimManager.Animator.GetAttachmentPointPose("Eyes");

            bool wasHoldPos = holdPosition;
            holdPosition = false;

            var animations = AnimManager.Animator.Animations;
            for (int i = 0; i < animations.Length; i++)
            {
                RunningAnimation anim = animations[i];
                if (anim.Running && anim.EasingFactor >= anim.meta.HoldEyePosAfterEasein)
                {
                    if (!wasHoldPos)
                    {
                        this.prevAnimModelMatrix = (float[])apap.AnimModelMatrix.Clone();
                    }
                    holdPosition = true;
                    break;
                }
            }

            updateLocalEyePos(apap, holdPosition ? prevAnimModelMatrix : apap.AnimModelMatrix);
        }

        private void updateLocalEyePos(AttachmentPointAndPose apap, float[] animModelMatrix)
        {
            AttachmentPoint ap = apap.AttachPoint;
            float[] ModelMat = Mat4f.Create();
            float bodyYaw = BodyYaw;
            float rotX = Properties.Client.Shape != null ? Properties.Client.Shape.rotateX : 0;
            float rotY = Properties.Client.Shape != null ? Properties.Client.Shape.rotateY : 0;
            float rotZ = Properties.Client.Shape != null ? Properties.Client.Shape.rotateZ : 0;
            float bodyPitch = WalkPitch;
            float lookOffset = (Pos.Pitch - GameMath.PI) / 9f;
            if (!Alive) lookOffset /= secondsDead * 10;

            Matrixf tmpModelMat = new Matrixf();
            tmpModelMat
                .Set(ModelMat)
                .RotateX(Pos.Roll + rotX * GameMath.DEG2RAD)
                .RotateY(bodyYaw + (90 + rotY) * GameMath.DEG2RAD)
                .RotateZ(bodyPitch + rotZ * GameMath.DEG2RAD)
                .Scale(Properties.Client.Size, Properties.Client.Size, Properties.Client.Size)
                .Translate(-0.5f, 0, -0.5f)
                .RotateX(sidewaysSwivelAngle)
                .Translate(ap.PosX / 16f - lookOffset * 1.3f, ap.PosY / 16f, ap.PosZ / 16f)
                .Mul(animModelMatrix)
                .Translate(0.07f, Alive ? 0.0f : 0.2f * Math.Min(1, secondsDead), 0f)
            ;

            float[] pos = new float[4] { 0, 0, 0, 1 };
            float[] endVec = Mat4f.MulWithVec4(tmpModelMat.Values, pos);

            LocalEyePos.Set(endVec[0], endVec[1], endVec[2]);
        }

        float strongWindAccum = 0;
        bool haveHandUseOrHit;
        float hitShakeMultiplier = 1f;
        public int HitFreezeRequestMs;
        float? hitFreezeRemainingMs;
        string hitFreezeTpAnimationCode;
        string hitFreezeFpAnimationCode;
        const float heldTpHitComboPitchThreshold = 12 * GameMath.DEG2RAD;
        const int heldTpHitComboResetDelay = 500;
        int heldTpHitComboIndex;
        int heldTpHitPendingComboIndex = -1;
        string heldTpHitPendingAnimation;
        CollectibleObject heldTpHitPendingCollectible;
        (HeldAttackDamageMode Mode, ITreeAttribute StackAttributes)? heldTpHitPendingDamageMode;
        string heldTpHitCurrentAnimation;
        CollectibleObject heldTpHitCurrentCollectible;
        (HeldAttackDamageMode Mode, ITreeAttribute StackAttributes)? heldTpHitCurrentDamageMode;
        (ItemStack Stack, EnumDamageType DamageType)? serverPreparedHeldAttack;
        (ItemStack Stack, EnumDamageType DamageType)? serverCommittedHeldAttack;
        long heldTpHitComboResetAtMs;
        public CollectibleObject HeldTpHitAwaitingStart;

        private void OnHeldTpHitAnimationStopped(string animation)
        {
            if (heldTpHitCurrentAnimation != null &&
                IsHeldTpHitAnimation(heldTpHitCurrentAnimation, animation) &&
                !animManager.IsAnimationActive(heldTpHitCurrentAnimation))
            {
                string stoppedAnimation = heldTpHitCurrentAnimation;
                heldTpHitCurrentAnimation = null;
                heldTpHitCurrentCollectible = null;
                heldTpHitCurrentDamageMode = null;
                AnimManager.StopAnimation(stoppedAnimation);
                if (!servercontrols.LeftMouseDown && heldTpHitComboIndex > 0) heldTpHitComboResetAtMs = World.ElapsedMilliseconds + heldTpHitComboResetDelay;
            }
        }

        private bool IsHeldTpHitAnimation(string animationMetaCode, string animation)
        {
            if (Properties.Client.AnimationsByMetaCode.TryGetValue(animationMetaCode, out AnimationMetaData animMeta))
            {
                animationMetaCode = animMeta.Animation;
            }

            return string.Equals(animationMetaCode, animation, StringComparison.OrdinalIgnoreCase);
        }

        internal void ResetHeldTpHitCombo()
        {
            heldTpHitComboIndex = 0;
            CancelPreparedHeldTpHitAnimation();
            heldTpHitCurrentAnimation = null;
            heldTpHitCurrentCollectible = null;
            heldTpHitCurrentDamageMode = null;
            heldTpHitComboResetAtMs = 0;
        }

        internal void CancelPreparedHeldTpHitAnimation()
        {
            heldTpHitPendingComboIndex = -1;
            heldTpHitPendingAnimation = null;
            heldTpHitPendingCollectible = null;
            heldTpHitPendingDamageMode = null;
        }

        private static HeldAttackDamageMode getHeldAttackDamageMode(ItemStack stack)
        {
            return stack?.Collectible.GetCollectibleInterface<IHeldAttackDamageModes>()?.GetDamageMode(stack);
        }

        private static (string[] High, string[] Mid, string[] Low, string[] Fallback) getHeldTpHitComboLists(CollectibleObject collectible, HeldAttackDamageMode mode)
        {
            return mode == null
                ? (collectible.HeldTpHitComboHigh, collectible.HeldTpHitComboMid, collectible.HeldTpHitComboLow, collectible.HeldTpHitCombo)
                : (mode.HeldTpHitComboHigh, mode.HeldTpHitComboMid, mode.HeldTpHitComboLow, mode.HeldTpHitCombo);
        }

        private string[] GetHeldTpHitComboForCurrentAim(string[] high, string[] mid, string[] low, string[] fallback)
        {
            if (high == null && mid == null && low == null)
            {
                return fallback;
            }

            float pitchOffset = GameMath.AngleRadDistance(GameMath.PI, Pos.Pitch);

            if (pitchOffset < -heldTpHitComboPitchThreshold && high?.Length > 0) return high;
            if (pitchOffset > heldTpHitComboPitchThreshold && low?.Length > 0) return low;
            if (mid?.Length > 0) return mid;

            return fallback;
        }

        private string GetNextHeldTpHitComboAnimation(CollectibleObject collectible, HeldAttackDamageMode mode, out int comboIndex)
        {
            comboIndex = -1;
            var (high, mid, low, fallback) = getHeldTpHitComboLists(collectible, mode);
            string[] combo = GetHeldTpHitComboForCurrentAim(high, mid, low, fallback);
            if (combo == null || combo.Length == 0) return null;

            comboIndex = heldTpHitComboIndex < combo.Length ? heldTpHitComboIndex : 0;
            return combo[comboIndex];
        }

        private bool ShouldUseHeldTpHitSprintAnimation(CollectibleObject collectible)
        {
            return collectible?.HeldTpHitSprintAnimation != null && servercontrols.TriesToMove && servercontrols.Sprint && !Swimming && !servercontrols.Sneak && !servercontrols.IsClimbing;
        }

        internal EnumHeldTpHitAim GetHeldTpHitAimIndicator(ItemStack stack)
        {
            var collectible = stack?.Collectible;
            if (collectible == null) return EnumHeldTpHitAim.None;
            if (ShouldUseHeldTpHitSprintAnimation(collectible)) return EnumHeldTpHitAim.Sprint;

            var (high, mid, low, fallback) = getHeldTpHitComboLists(collectible, getHeldAttackDamageMode(stack));
            if (high?.Length > 0 || mid?.Length > 0 || low?.Length > 0)
            {
                string[] combo = GetHeldTpHitComboForCurrentAim(high, mid, low, fallback);
                if (ReferenceEquals(combo, high)) return EnumHeldTpHitAim.High;
                if (ReferenceEquals(combo, low)) return EnumHeldTpHitAim.Low;
                if (ReferenceEquals(combo, mid)) return EnumHeldTpHitAim.Mid;
            }

            return EnumHeldTpHitAim.None;
        }

        private string GetNextHeldTpHitAnimation(CollectibleObject collectible, HeldAttackDamageMode mode, out int comboIndex)
        {
            comboIndex = -1;
            if (collectible == null) return null;

            if (ShouldUseHeldTpHitSprintAnimation(collectible))
            {
                return collectible.HeldTpHitSprintAnimation;
            }

            return GetNextHeldTpHitComboAnimation(collectible, mode, out comboIndex) ?? mode?.HeldTpHitAnimation;
        }

        private bool hasPreparedHeldTpHitAnimation(CollectibleObject collectible, ItemStack stack)
        {
            if (heldTpHitPendingAnimation == null || !ReferenceEquals(heldTpHitPendingCollectible, collectible)) return false;
            if (heldTpHitPendingDamageMode == null) return true;
            return ReferenceEquals(heldTpHitPendingDamageMode.Value.StackAttributes, stack?.TempAttributes);
        }

        private bool hasCurrentHeldTpHitAnimation(CollectibleObject collectible, ItemStack stack)
        {
            if (heldTpHitCurrentAnimation == null || !ReferenceEquals(heldTpHitCurrentCollectible, collectible)) return false;
            if (heldTpHitCurrentDamageMode == null) return true;
            return ReferenceEquals(heldTpHitCurrentDamageMode.Value.StackAttributes, stack?.TempAttributes);
        }

        internal void PrepareHeldTpHitAnimation(CollectibleObject collectible, ItemSlot slot)
        {
            if (heldTpHitComboResetAtMs > 0 && World.ElapsedMilliseconds >= heldTpHitComboResetAtMs)
            {
                ResetHeldTpHitCombo();
            }
            heldTpHitComboResetAtMs = 0;
            var stack = slot?.Itemstack;
            if (hasCurrentHeldTpHitAnimation(collectible, stack) || hasPreparedHeldTpHitAnimation(collectible, stack)) return;

            var mode = getHeldAttackDamageMode(stack);
            heldTpHitPendingDamageMode = mode == null ? null : (mode, stack.TempAttributes);
            heldTpHitPendingAnimation = GetNextHeldTpHitAnimation(collectible, mode, out heldTpHitPendingComboIndex);
            heldTpHitPendingCollectible = collectible;
        }

        internal string GetHeldTpHitAnimation(CollectibleObject collectible, ItemSlot slot, string fallbackAnimation)
        {
            var stack = slot?.Itemstack;
            if (hasPreparedHeldTpHitAnimation(collectible, stack)) return heldTpHitPendingAnimation;
            if (hasCurrentHeldTpHitAnimation(collectible, stack)) return heldTpHitCurrentAnimation;
            return GetNextHeldTpHitAnimation(collectible, getHeldAttackDamageMode(stack), out _) ?? fallbackAnimation;
        }

        private string CommitHeldTpHitAnimation(ItemStack stack, string resolvedAnimation, out bool? preparedMode)
        {
            var collectible = stack?.Collectible;
            bool hasPreparedAnimation = hasPreparedHeldTpHitAnimation(collectible, stack);
            preparedMode = null;
            var mode = hasPreparedAnimation ? heldTpHitPendingDamageMode?.Mode : getHeldAttackDamageMode(stack);
            int comboIndex = heldTpHitPendingComboIndex;
            string animation = hasPreparedAnimation ? heldTpHitPendingAnimation : GetNextHeldTpHitAnimation(collectible, mode, out comboIndex);

            CancelPreparedHeldTpHitAnimation();
            if (animation == null) return resolvedAnimation;
            if (!string.Equals(resolvedAnimation, animation, StringComparison.OrdinalIgnoreCase) &&
                !(hasCurrentHeldTpHitAnimation(collectible, stack) && string.Equals(resolvedAnimation, heldTpHitCurrentAnimation, StringComparison.OrdinalIgnoreCase)))
            {
                return resolvedAnimation;
            }

            heldTpHitCurrentAnimation = animation;
            heldTpHitCurrentCollectible = collectible;
            heldTpHitCurrentDamageMode = mode == null ? null : (mode, stack.TempAttributes);
            if (mode != null) preparedMode = hasPreparedAnimation;
            if (comboIndex >= 0) heldTpHitComboIndex = comboIndex + 1;
            return animation;
        }

        public void StageHeldAttackDamageMode(ItemSlot slot, EnumDamageType damageType)
        {
            var stack = slot?.Itemstack;
            if (stack != null && ReferenceEquals(slot, RightHandItemSlot))
            {
                serverPreparedHeldAttack = (stack, damageType);
            }
        }

        public EnumDamageType? GetHeldAttackDamageType(ItemSlot slot)
        {
            var stack = slot?.Itemstack;
            if (World.Side == EnumAppSide.Server)
            {
                var attack = serverCommittedHeldAttack;
                return attack != null && ReferenceEquals(attack.Value.Stack, stack) && ReferenceEquals(slot, RightHandItemSlot)
                    ? attack.Value.DamageType
                    : null;
            }

            var current = heldTpHitCurrentDamageMode;
            return current != null
                && ReferenceEquals(current.Value.StackAttributes, stack?.TempAttributes)
                && ReferenceEquals(heldTpHitCurrentCollectible, stack?.Collectible)
                && ReferenceEquals(slot, RightHandItemSlot)
                ? current.Value.Mode.DamageType
                : null;
        }

        private string startHeldTpHitAnimation(ItemSlot slot, ItemStack stack, PlayerAnimationManager animManager, string animation, float speedMultiplier, bool resetHandUse = false)
        {
            animation = CommitHeldTpHitAnimation(stack, animation, out bool? preparedMode);
            if (animManager.lastRunningHeldHitAnimation != animation) animManager.StopAnimation(animManager.lastRunningHeldHitAnimation);
            if (resetHandUse) controls.HandUse = EnumHandInteract.None;
            hitShakeMultiplier = 1f;
            FinishHitFreeze();
            animManager.StartHeldHitAnim(animation, speedMultiplier);

            if (preparedMode.HasValue && Api is ICoreClientAPI capi)
            {
                capi.Network.SendEntityPacket(EntityId, (int)EntityClientPacketId.HeldAttackCommitted, preparedMode.Value ? SerializerUtil.SerializedOne : SerializerUtil.SerializedZero);
            }

            haveHandUseOrHit = true;
            slot?.Itemstack?.Collectible.OnHeldActionAnimStart(slot, this, EnumHandInteract.HeldItemAttack);
            return animation;
        }

        public void HandleSeraphHandAnimations(float dt)
        {
            protectEyesFromWind(dt);

            // Prevent this method from getting called for other players on the client side because it has incomplete information (servercontrols&interact are not synced to client)
            // It's also not necessary to call this method because the server will sync the animations to the client
            if (Api is ICoreClientAPI capi && capi.World.Player.PlayerUID != PlayerUID) return;

            ItemSlot rightSlot = RightHandItemSlot;
            ItemStack rightstack = rightSlot is ItemSlotSkill ? null : rightSlot?.Itemstack;

            EnumHandInteract interact = servercontrols.HandUse;

            long elapsedMilliseconds = World.ElapsedMilliseconds;
            if (heldTpHitComboResetAtMs > 0 && elapsedMilliseconds >= heldTpHitComboResetAtMs)
            {
                ResetHeldTpHitCombo();
            }
            if (servercontrols.LeftMouseDown)
            {
                heldTpHitComboResetAtMs = 0;
            }
            else if (heldTpHitCurrentAnimation == null && heldTpHitComboIndex > 0 && heldTpHitComboResetAtMs == 0)
            {
                heldTpHitComboResetAtMs = elapsedMilliseconds + heldTpHitComboResetDelay;
            }

            PlayerAnimationManager plrAnimMngr = this.AnimManager as PlayerAnimationManager;

            bool nowUseStack = interact == EnumHandInteract.BlockInteract || interact == EnumHandInteract.HeldItemInteract || (servercontrols.RightMouseDown && !servercontrols.LeftMouseDown);
            bool wasUseStack = plrAnimMngr.IsHeldUseActive();

            bool nowHitStack = interact == EnumHandInteract.HeldItemAttack || servercontrols.LeftMouseDown;
            if (HeldTpHitAwaitingStart != null && (interact != EnumHandInteract.HeldItemAttack || !ReferenceEquals(HeldTpHitAwaitingStart, rightstack?.Collectible)))
            {
                HeldTpHitAwaitingStart = null;
            }
            bool hitAwaitingStart = HeldTpHitAwaitingStart != null;
            bool wasHitStack = plrAnimMngr.IsHeldHitActive(1f);
            bool startedHeldHitAnim = false;

            string nowHeldRightUseAnim = rightstack?.Collectible.GetHeldTpUseAnimation(rightSlot, this);
            string nowHeldRightHitAnim = rightstack?.Collectible.GetHeldTpHitAnimation(rightSlot, this);
            string nowHeldRightIdleAnim = rightstack?.Collectible.GetHeldTpIdleAnimation(rightSlot, this, EnumHand.Right);
            string nowHeldLeftIdleAnim = LeftHandItemSlot?.Itemstack?.Collectible.GetHeldTpIdleAnimation(LeftHandItemSlot, this, EnumHand.Left);
            string nowHeldRightReadyAnim = rightstack?.Collectible.GetHeldReadyAnimation(rightSlot, this, EnumHand.Right);

            if (LeftHandItemSlot != null)
            {
                if (!LeftHandItemSlot.Empty && LeftHandItemSlot.Itemstack.Collectible is IHeldHandAnimOverrider roverrider)
                {
                    if (!roverrider.AllowHeldIdleHandAnim(this, RightHandItemSlot, EnumHand.Right)) nowHeldRightIdleAnim = null;
                }
                if (!RightHandItemSlot.Empty && RightHandItemSlot.Itemstack.Collectible is IHeldHandAnimOverrider loverrider)
                {
                    if (!loverrider.AllowHeldIdleHandAnim(this, LeftHandItemSlot, EnumHand.Right)) nowHeldLeftIdleAnim = null;
                }
            }


            bool mouseButtonsReleased = !servercontrols.LeftMouseDown && !servercontrols.RightMouseDown;
            bool readyAnimationChanged = mouseButtonsReleased
                && plrAnimMngr.HeldRightReadyAnimChanged(nowHeldRightReadyAnim) && getHeldAttackDamageMode(rightstack) != null;
            bool shouldRightReadyStack =
                mouseButtonsReleased && (haveHandUseOrHit || readyAnimationChanged)
            //    && Controls.HandUse == EnumHandInteract.None - Cannot wait until fully complete, need to start at 95% completion of the action
                && !plrAnimMngr.IsAnimationActiveOrRunning(plrAnimMngr.lastRunningHeldHitAnimation) && !plrAnimMngr.IsAnimationActiveOrRunning(plrAnimMngr.lastRunningHeldUseAnimation)
            ;
            bool isRightReadyStack = plrAnimMngr.IsRightHeldReadyActive();

            bool shouldRightIdleStack =
                nowHeldRightIdleAnim != null &&
                !nowUseStack && !nowHitStack &&
                !shouldRightReadyStack &&
                /*!isRightReadyStack &&  - why was this here?? It causes endless loops! */
                !plrAnimMngr.IsAnimationActiveOrRunning(plrAnimMngr.lastRunningHeldHitAnimation) &&
                !plrAnimMngr.IsAnimationActiveOrRunning(plrAnimMngr.lastRunningHeldUseAnimation)
            ;

            bool isRightIdleStack = plrAnimMngr.IsRightHeldActive();

            bool shouldLeftIdleStack = nowHeldLeftIdleAnim != null;
            bool isLeftIdleStack = plrAnimMngr.IsLeftHeldActive();

            if (rightstack == null)
            {
                nowHeldRightHitAnim = "breakhand";
                nowHeldRightUseAnim = "interactstatic";

                if (EntitySelection != null && EntitySelection.Entity.Pos.DistanceTo(Pos) <= 1.15 && EntitySelection.Entity.GetInterface<IPettable>()?.CanPet(this) != false)
                {
                    if (EntitySelection.Entity.SelectionBox.Y2 > 0.8) nowHeldRightUseAnim = "petlarge";
                    if (EntitySelection.Entity.SelectionBox.Y2 <= 0.8 && controls.Sneak) nowHeldRightUseAnim = "petsmall";
                    if (EntitySelection.Entity is EntityPlayer eplr && !eplr.controls.FloorSitting) nowHeldRightUseAnim = "petseraph";
                }
            }


            if (shouldRightReadyStack && (!isRightReadyStack || readyAnimationChanged))
            {
                plrAnimMngr.StopRightHeldIdleAnim();
                plrAnimMngr.StartHeldReadyAnim(nowHeldRightReadyAnim);
                haveHandUseOrHit = false;
            }

            if ((nowUseStack != wasUseStack || plrAnimMngr.HeldUseAnimChanged(nowHeldRightUseAnim)) && !nowHitStack /* this prevents jitter when doing left click scything and then holding right mouse button */)
            {
                plrAnimMngr.StopHeldUseAnim();

                if (nowUseStack)
                {
                    plrAnimMngr.StartHeldUseAnim(nowHeldRightUseAnim);
                    haveHandUseOrHit = true;
                }
            }

            if (nowHitStack != wasHitStack || plrAnimMngr.HeldHitAnimChanged(nowHeldRightHitAnim))
            {
                float heldHitAnimationSpeedMultiplier = Swimming ? 0.7f : 1f;
                bool nowauthoritative = plrAnimMngr.IsAuthoritative(nowHeldRightHitAnim);
                bool curauthoritative = plrAnimMngr.IsHeldHitAuthoritative();

                if (!curauthoritative)
                {
                    plrAnimMngr.StopHeldAttackAnim();
                    plrAnimMngr.StopAnimation(plrAnimMngr.lastRunningHeldHitAnimation); // Needed for some reason. Doesn't stop otherwise when left mouse + empty hand and then scroll wheel active slot to pickaxe
                }

                string previousHeldHitAnimation = plrAnimMngr.lastRunningHeldHitAnimation;
                if (previousHeldHitAnimation != null && curauthoritative)
                {
                    if (servercontrols.LeftMouseDown || hitAwaitingStart)
                    {
                        nowHeldRightHitAnim = startHeldTpHitAnimation(rightSlot, rightstack, plrAnimMngr, nowHeldRightHitAnim, heldHitAnimationSpeedMultiplier, !hitAwaitingStart);
                        startedHeldHitAnim = true;
                    }

                } else
                {
                    if (nowauthoritative) nowHitStack = servercontrols.LeftMouseDown || hitAwaitingStart;
                    if (!curauthoritative && nowHitStack)
                    {
                        nowHeldRightHitAnim = startHeldTpHitAnimation(rightSlot, rightstack, plrAnimMngr, nowHeldRightHitAnim, heldHitAnimationSpeedMultiplier);
                        startedHeldHitAnim = true;
                    }
                }
            }

            if (startedHeldHitAnim && nowHeldRightHitAnim != null && World is IClientWorldAccessor world
                && world.Player.Entity == this
                && Properties.Client.AnimationsByMetaCode.TryGetValue(nowHeldRightHitAnim, out var shakeAnimation)
                && shakeAnimation.Attributes?["missShakeAtFrame"] is { Exists: true } missShakeAttribute)
            {
                AnimManager.RegisterFrameCallback(new AnimFrameCallback()
                {
                    Animation = shakeAnimation.Animation,
                    Frame = missShakeAttribute.AsFloat(),
                    Callback = () =>
                    {
                        if (hitShakeMultiplier == 1f) world.AddCameraShake(0.25f);
                    }
                });
            }

            if (startedHeldHitAnim && BlockSelection != null && nowHeldRightHitAnim != null && Properties.Client.AnimationsByMetaCode.TryGetValue(nowHeldRightHitAnim, out AnimationMetaData animMeta))
            {
                Block block = World.BlockAccessor.GetBlock(BlockSelection.Position);

                // Don't play sound twice in the same frame
                if (block.GetResistance(Api.World.BlockAccessor, BlockSelection.Position) <= 0) return;
                if (Player.WorldData.CurrentGameMode == EnumGameMode.Creative) return;


                float[] damageAtFrames = animMeta.Attributes?["damageAtFrames"].AsArray<float>(null);
                if (damageAtFrames == null || damageAtFrames.Length == 0)
                {
                    float damageAtFrame = animMeta.Attributes?["damageAtFrame"].AsFloat(-1) ?? -1;
                    if (damageAtFrame >= 0) damageAtFrames = new float[] { damageAtFrame };
                }

                if (damageAtFrames != null)
                {
                    IPlayer player = Player;

                    foreach (float damageAtFrame in damageAtFrames)
                    {
                        if (damageAtFrame < 0) continue;

                        AnimManager.RegisterFrameCallback(new AnimFrameCallback()
                        {
                            Animation = animMeta.Animation,
                            Frame = damageAtFrame,
                            RepeatEachIteration = true,
                            Callback = () =>
                            {
                                BlockSelection blockSel = BlockSelection;
                                if (blockSel == null) return;

                                Block block = World.BlockAccessor.GetBlock(blockSel.Position);
                                if (block.GetEstimatedBreakingTime(player, blockSel, player.InventoryManager.ActiveHotbarSlot) < 2f) return;
                                BlockSounds sounds = block.GetSounds(World.BlockAccessor, blockSel);
                                if (sounds == null) return;

                                World.PlaySoundAt(
                                    sounds.GetHitSound(player),
                                    blockSel.Position.X + blockSel.HitPosition.X,
                                    blockSel.Position.InternalY + blockSel.HitPosition.Y,
                                    blockSel.Position.Z + blockSel.HitPosition.Z,
                                    blockSel.Position.dimension,
                                    player
                                );
                            }
                        });
                    }
                }
            }

            if (shouldRightIdleStack != isRightIdleStack || plrAnimMngr.RightHeldIdleChanged(nowHeldRightIdleAnim))
            {
                plrAnimMngr.StopRightHeldIdleAnim();

                if (shouldRightIdleStack)
                {
                    plrAnimMngr.StartRightHeldIdleAnim(nowHeldRightIdleAnim);
                }
            }

            if (shouldLeftIdleStack != isLeftIdleStack || plrAnimMngr.LeftHeldIdleChanged(nowHeldLeftIdleAnim))
            {
                plrAnimMngr.StopLeftHeldIdleAnim();

                if (shouldLeftIdleStack)
                {
                    plrAnimMngr.StartLeftHeldIdleAnim(nowHeldLeftIdleAnim);
                }
            }
        }

        protected void protectEyesFromWind(float dt)
        {
            if (Api?.Side == EnumAppSide.Client && AnimManager != null)
            {
                var climate = this.selfClimateCond;
                float discomfortLevelSandstorm = climate == null ? 0 : (GlobalConstants.CurrentWindSpeedClient.Length() * (1 - climate.WorldgenRainfall) * (1 - climate.Rainfall));
                float discomfortColdSnowStorm = climate == null ? 0 : (GlobalConstants.CurrentWindSpeedClient.Length() * climate.Rainfall * Math.Max(0, (1 - climate.Temperature) / 5f));
                float discomfortLevel = Math.Max(discomfortLevelSandstorm, discomfortColdSnowStorm);

                strongWindAccum = (discomfortLevel > 0.68 && !Swimming) ? strongWindAccum + dt : 0;

                float windAngle = (float)Math.Atan2(GlobalConstants.CurrentWindSpeedClient.X, GlobalConstants.CurrentWindSpeedClient.Z);
                float yawDiff = GameMath.AngleRadDistance(windAngle, Pos.Yaw + GameMath.PI);
                bool lookingIntoWind = Math.Abs(yawDiff) < 45 * GameMath.DEG2RAD;
                bool isOutside = GlobalConstants.CurrentDistanceToRainfallClient < 6;

                if (Alive && isOutside && lookingIntoWind && RightHandItemSlot?.Empty == true && strongWindAccum > 2 && Player.WorldData.CurrentGameMode != EnumGameMode.Creative && !hasEyeProtectiveGear())
                {
                    AnimManager.StartAnimation("protecteyes");
                }
                else
                {
                    if (AnimManager.IsAnimationActive("protecteyes")) AnimManager.StopAnimation("protecteyes");
                }
            }
        }

        private bool hasEyeProtectiveGear()
        {
            return Attributes.GetBool("hasProtectiveEyeGear"); // Set in EntityBehaviorPlayerInventory.cs
        }

        private bool canStandUp()
        {
            tmpCollBox.Set(SelectionBox);
            tmpCollPos.Set(Pos.X, Pos.Y, Pos.Z);

            bool collideSneaking = World.CollisionTester.IsColliding(World, tmpCollBox, tmpCollPos, Pos.Dimension, false);

            tmpCollBox.Y2 = Properties.CollisionBoxSize.Y;
            tmpCollBox.Y1 += 1f; // Don't care about the bottom block
            bool collideStanding = World.CollisionTester.IsColliding(World, tmpCollBox, tmpCollPos, Pos.Dimension, false);

            if (!collideStanding) return true;
            if (!collideSneaking) return false;

            // So we don't allow standing up enter another obstacle above the crouched body
            tmpCollBox.Y1 = Math.Max(tmpCollBox.Y1, SelectionBox.Y2);
            return tmpCollBox.Y1 >= tmpCollBox.Y2 || !World.CollisionTester.IsColliding(World, tmpCollBox, tmpCollPos, Pos.Dimension, false);
        }

        protected override bool onAnimControls(AnimationMetaData anim, bool wasActive, bool nowActive)
        {
            if (Api is ICoreClientAPI capi && anim.TriggeredBy?.MatchExact == true && anim.Animation == "sitflooridle")
            {
                bool edgeSitActive = this.AnimManager.IsAnimationActive("sitidle");
                if (this != capi.World.Player.Entity)
                {
                    if (edgeSitActive && AnimManager.IsAnimationActive("sitflooridle"))
                    {
                        AnimManager.StopAnimation("sitflooridle");
                    }
                    return edgeSitActive;
                }
                bool canDoEdgeSit = canPlayEdgeSitAnim();
                wasActive |= edgeSitActive;

                if (nowActive)
                {
                    bool floorSitActive = this.AnimManager.IsAnimationActive(anim.Animation);

                    if (canDoEdgeSit)
                    {
                        if (floorSitActive)
                        {
                            AnimManager.StopAnimation(anim.Animation);
                        }
                        if (!edgeSitActive)
                        {
                            AnimManager.StartAnimation("sitflooredge");
                            capi.Network.SendEntityPacket(EntityId, (int)EntityClientPacketId.SitfloorEdge, SerializerUtil.SerializedOne);
                            BodyYaw = (float)Math.Round(BodyYaw * GameMath.RAD2DEG / 90) * 90f * GameMath.DEG2RAD;

                            BodyYawLimits = new AngleConstraint(BodyYaw, 0.2f);
                            HeadYawLimits = new AngleConstraint(BodyYaw, GameMath.PIHALF * 0.95f);
                        }
                        return true;
                    }
                    if (edgeSitActive && !canDoEdgeSit && !floorSitActive)
                    {
                        AnimManager.StopAnimation("sitidle");
                        capi.Network.SendEntityPacket(EntityId, (int)EntityClientPacketId.SitfloorEdge, SerializerUtil.SerializedZero);
                        BodyYawLimits = null;
                        HeadYawLimits = null;
                    }
                }
                else
                {
                    if (wasActive)
                    {
                        AnimManager.StopAnimation("sitidle");
                        capi.Network.SendEntityPacket(EntityId, (int)EntityClientPacketId.SitfloorEdge, SerializerUtil.SerializedZero);
                        BodyYawLimits = null;
                        HeadYawLimits = null;
                    }

                    return false;
                }

                return canDoEdgeSit;
            }

            return false;
        }

        protected bool canPlayEdgeSitAnim()
        {
            var bl = Api.World.BlockAccessor;
            var pos = Pos.XYZ;

            float byaw = BodyYawLimits == null ? Pos.Yaw : BodyYawLimits.CenterRad;
            float cosYaw = GameMath.Cos(byaw + GameMath.PI / 2);
            float sinYaw = GameMath.Sin(byaw + GameMath.PI / 2);
            var frontBelowPos = new Vec3d(Pos.X + sinYaw * 0.3f, Pos.Y - 1, Pos.Z + cosYaw * 0.3f).AsBlockPos;

            Block frontBelowBlock = bl.GetBlock(frontBelowPos);
            var frontBellowCollBoxes = frontBelowBlock.GetCollisionBoxes(bl, frontBelowPos);
            if (frontBellowCollBoxes == null || frontBellowCollBoxes.Length == 0) return true;

            double sitHeight = pos.Y - (frontBelowPos.Y + frontBellowCollBoxes.Max(box => box.Y2));

            return sitHeight >= 0.45;
        }


        /// <summary>
        /// Might be called outside the main thread.
        /// </summary>
        /// <param name="type"></param>
        /// <param name="spawnPosition"></param>
        /// <param name="sc"></param>
        /// <returns></returns>
        public virtual bool CanSpawnNearby(EntityProperties type, Vec3d spawnPosition, RuntimeSpawnConditions sc)
        {
            if (OnCanSpawnNearby != null)
            {
                return OnCanSpawnNearby(type, spawnPosition, sc);
            }

            return true;
        }

        public override void OnFallToGround(double motionY)
        {
            IPlayer player = World.PlayerByUid(PlayerUID);

            if (player?.WorldData?.CurrentGameMode != EnumGameMode.Spectator && motionY < -0.1)
            {
                EntityPos pos = Pos;
                BlockPos tmpPos = new BlockPos((int)pos.X, (int)(pos.Y - 0.1f), (int)pos.Z, pos.Dimension);
                BlockSelection blockSel = new BlockSelection() { Position = tmpPos, Face = BlockFacing.UP };

                var blockUnder = GetNearestBlockSoundSource(tmpPos, -0.1, BlockLayersAccess.MostSolid, true);

                var soundWalk =
                    GetNearestBlockSoundSource(tmpPos, -0.1, BlockLayersAccess.MostSolid, true)?.GetSounds(Api.World.BlockAccessor, blockSel)?.Walk ??
                    GetNearestBlockSoundSource(tmpPos, -0.7, BlockLayersAccess.MostSolid, true)?.GetSounds(Api.World.BlockAccessor, blockSel)?.Walk     // Stairs and Fences are a special snowflake
                ;

                if (soundWalk != null && !Swimming)
                {
                    World.PlaySoundAt(soundWalk ?? new SoundAttributes(), this, player, 1.5f);
                }

                OnImpact?.Invoke(motionY);
            }

            base.OnFallToGround(motionY);
        }



        /// <summary>
        /// Returns null if there is no nearby sound source
        /// </summary>
        /// <param name="tmpPos">Might get intentionally modified if the nearest sound source the player is intersecting with is in an adjacent block</param>
        /// <param name="yOffset"></param>
        /// <param name="blockLayer"></param>
        /// <param name="usecollisionboxes"></param>
        /// <returns></returns>
        public Block GetNearestBlockSoundSource(BlockPos tmpPos, double yOffset, int blockLayer, bool usecollisionboxes)
        {
            EntityPos pos = Pos;
            Cuboidd entityBox = new Cuboidd();
            Cuboidf colBox = CollisionBox;
            entityBox.SetAndTranslate(colBox, pos.X, pos.Y + yOffset, pos.Z);
            entityBox.GrowBy(-0.001, 0, -0.001);   // Prevent detection when hardly inside, just touching  (movement system or rounding errors can push an entity fractionally inside a block)

            int yo = (int)(pos.Y + yOffset);
            tmpPos.Set(pos.XInt, yo, pos.ZInt);
            BlockSelection blockSel = new BlockSelection() { Position = tmpPos, Face = BlockFacing.DOWN };
            Block block = getSoundSourceBlockAt(entityBox, blockSel, blockLayer, usecollisionboxes);
            if (block != null) return block;


            double xdistToBlockCenter = GameMath.Mod(pos.X, 1.0) - 0.5;
            double zdistToBlockCenter = GameMath.Mod(pos.Z, 1.0) - 0.5;

            int adjacentX = pos.XInt + Math.Sign(xdistToBlockCenter);
            int adjacentZ = pos.ZInt + Math.Sign(zdistToBlockCenter);

            // A bit of extra code to prioritise the block in x-direction if that one is closer than the block in z-direction and vice versa
            int nearerNeibX, furtherNeibX, nearerNeibZ, furtherNeibZ;
            if (Math.Abs(xdistToBlockCenter) > Math.Abs(zdistToBlockCenter))
            {
                nearerNeibX = adjacentX;
                nearerNeibZ = pos.ZInt;

                furtherNeibX = pos.XInt;
                furtherNeibZ = adjacentZ;
            } else
            {
                nearerNeibX = pos.XInt;
                nearerNeibZ = adjacentZ;

                furtherNeibX = adjacentX;
                furtherNeibZ = pos.ZInt;
            }

            return
                getSoundSourceBlockAt(entityBox, blockSel.SetPos(nearerNeibX, yo, nearerNeibZ), blockLayer, usecollisionboxes) ??
                getSoundSourceBlockAt(entityBox, blockSel.SetPos(furtherNeibX, yo, furtherNeibZ), blockLayer, usecollisionboxes) ??
                getSoundSourceBlockAt(entityBox, blockSel.SetPos(adjacentX, yo, adjacentZ), blockLayer, usecollisionboxes)
            ;
        }


        protected Block getSoundSourceBlockAt(Cuboidd entityBox, BlockSelection blockSel, int blockLayer, bool usecollisionboxes)
        {
            Block block = World.BlockAccessor.GetBlock(blockSel.Position, blockLayer);
            if (!usecollisionboxes && block.GetSounds(Api.World.BlockAccessor, blockSel)?.Inside == null) return null;

            Cuboidf[] blockBoxes = usecollisionboxes ? block.GetCollisionBoxes(World.BlockAccessor, blockSel.Position) : block.GetSelectionBoxes(World.BlockAccessor, blockSel.Position);
            if (blockBoxes == null) return null;

            for (int i = 0; i < blockBoxes.Length; i++)
            {
                Cuboidf blockBox = blockBoxes[i];
                if (blockBox != null && entityBox.Intersects(blockBox, blockSel.Position.X, blockSel.Position.Y, blockSel.Position.Z))
                {
                    return block;
                }
            }

            return null;
        }





        public override bool TryGiveItemStack(ItemStack itemstack)
        {
            IPlayer player = World.PlayerByUid(PlayerUID);
            if (player != null) return player.InventoryManager.TryGiveItemstack(itemstack, true);
            return false;
        }


        public override void Die(EnumDespawnReason reason = EnumDespawnReason.Death, DamageSource damageSourceForDeath = null)
        {
            base.Die(reason, damageSourceForDeath);

            DeathReason = damageSourceForDeath;
            DespawnReason = null;
            DeadNotify = true;
            TryStopHandAction(true, EnumItemUseCancelReason.Death);
            TryUnmount();
            WatchedAttributes.SetFloat("intoxication", 0);
            WatchedAttributes.SetFloat("psychedelic", 0);
        }

        public override bool TryMount(IMountableSeat onmount)
        {
            bool ok = base.TryMount(onmount);
            if (ok && Alive && Player != null)
            {
                Player.WorldData.FreeMove = false;
            }
            return ok;
        }

        public override void Revive()
        {
            base.Revive();

            LastReviveTotalHours = Api.World.Calendar.TotalHours;
            IsPerformingMeleeAttack = false;

            (Api as ICoreServerAPI)?.Network.SendEntityPacket(Api.World.PlayerByUid(PlayerUID) as IServerPlayer, this.EntityId, (int)EntityServerPacketId.Revive);
        }


        public override void PlayEntitySound(string type, IPlayer dualCallByPlayer = null)
        {
            if (type == "hurt")
            {
                talkUtil?.Talk(EnumTalkType.Hurt2);
                return;
            }
            if (type == "smallhurt")
            {
                talkUtil?.Talk(EnumTalkType.Smallhurt);
                return;
            }
            if (type == "death")
            {
                talkUtil?.Talk(EnumTalkType.Death);
                return;
            }

            base.PlayEntitySound(type, dualCallByPlayer);
        }

        protected static Dictionary<string, EnumTalkType> talkTypeByAnimation = new Dictionary<string, EnumTalkType>()
        {
            { "wave", EnumTalkType.Meet },
            { "nod", EnumTalkType.Purchase },
            { "rage", EnumTalkType.Complain },
            { "shrug", EnumTalkType.Shrug },
            { "facepalm", EnumTalkType.IdleShort },
            { "laugh", EnumTalkType.Laugh },
        };

        public override void OnReceivedServerPacket(int packetId, SerializedData packetData)
        {
            switch((EntityServerPacketId)packetId)
            {
                case EntityServerPacketId.Revive:
                    AnimManager?.StopAnimation("die");
                    return; // return, not break !


                case EntityServerPacketId.Emote:
                    {
                        string animation = packetData.Deserialize<string>();
                        StartAnimation(animation);

                        if (talkTypeByAnimation.TryGetValue(animation, out var talktype))
                        {
                            talkUtil?.Talk(talktype);
                        }

                        break;
                    }

                case EntityServerPacketId.EmoteStop:
                    {
                        StopAnimation(packetData.Deserialize<string>());
                        break;
                    }

                case EntityServerPacketId.Death:
                    TryStopHandAction(true, EnumItemUseCancelReason.Death);

                    break;


                case (EntityServerPacketId)EntityTalkUtil.TalkPacketId:
                {
                    var tt = packetData.Deserialize<EnumTalkType>();

                    if (tt != EnumTalkType.Death && !Alive) return;

                    talkUtil.Talk(tt);

                    break;
                }


                case EntityServerPacketId.PlayPlayerAnim:
                    AnimManager.StartAnimation(packetData.Deserialize<string>());

                    break;


                case EntityServerPacketId.Teleport when MountedOn?.Entity != null:
                {
                    var mountEntity = MountedOn.Entity;

                    var newPos = packetData.Deserialize<Vec3d>();
                    if ((Api as ICoreClientAPI).World.Player.Entity.EntityId == EntityId)
                    {
                        mountEntity.Pos.SetPosWithDimension(newPos);
                    }
                    mountEntity.Pos.SetPosWithDimension(newPos);

                    break;
                }
            }

            base.OnReceivedServerPacket(packetId, packetData);
        }
        public override void OnReceivedClientPacket(IServerPlayer player, int packetId, SerializedData packetData, ref CachedAccessPerms perms)
        {
            base.OnReceivedClientPacket(player, packetId, packetData, ref perms);

            if (packetId == (int)EntityClientPacketId.HeldAttackCommitted)
            {
                receiveHeldAttackCommitted(player, packetData);
            }
            else if (packetId == (int)EntityClientPacketId.SitfloorEdge)
            {
                if (player.Entity != this) return;

                if (packetData.Deserialize<int>() > 0)
                {
                    AnimManager.StopAnimation("sitidle");
                    AnimManager.StartAnimation("sitflooredge");
                }
                else
                {
                    AnimManager.StopAnimation("sitflooredge");
                }
            }
        }

        private void receiveHeldAttackCommitted(IServerPlayer player, SerializedData packetData)
        {
            if (player.Entity != this || !Alive || player.WorldData.CurrentGameMode == EnumGameMode.Spectator) return;

            bool prepared = packetData.RawData.SequenceEqual(SerializerUtil.SerializedOne);
            if (!prepared && !packetData.RawData.SequenceEqual(SerializerUtil.SerializedZero)) return;

            var stack = RightHandItemSlot?.Itemstack;
            var mode = getHeldAttackDamageMode(stack);
            if (mode == null) return;

            var attack = serverPreparedHeldAttack;
            EnumDamageType? preparedDamageType = prepared && attack != null && ReferenceEquals(attack.Value.Stack, stack)
                ? attack.Value.DamageType
                : null;
            if (preparedDamageType == null && !(MountedOn?.Controls ?? servercontrols).LeftMouseDown) return;

            serverPreparedHeldAttack = null;
            serverCommittedHeldAttack = (stack, preparedDamageType ?? mode.DamageType);
        }

        public override bool ShouldReceiveDamage(DamageSource damageSource, float damage)
        {
            EnumGameMode mode = World?.PlayerByUid(PlayerUID)?.WorldData?.CurrentGameMode ?? EnumGameMode.Survival;
            if ((mode == EnumGameMode.Creative || mode == EnumGameMode.Spectator) &&
                damageSource?.Type != EnumDamageType.Heal)
            {
                return false;
            }

            if (damageSource.CauseEntity is EntityPlayer fromPlayer && World.Api is ICoreServerAPI sapi)
            {
                if (!sapi.Server.Config.AllowPvP || !fromPlayer.Player.HasPrivilege("attackplayers"))
                {
                    return false;
                }
            }

            return base.ShouldReceiveDamage(damageSource, damage);
        }

        public override void Ignite()
        {
            EnumGameMode mode = World?.PlayerByUid(PlayerUID)?.WorldData?.CurrentGameMode ?? EnumGameMode.Survival;
            if (mode == EnumGameMode.Creative || mode == EnumGameMode.Spectator) return;

            base.Ignite();
        }

        public void StartHitFreeze(string animation, int durationMs)
        {
            if (animation == null || durationMs <= 0 || hitFreezeRemainingMs != null) return;

            var tpAnimation = TpAnimManager.GetAnimationState(animation);
            var fpAnimation = World.Side == EnumAppSide.Client ? SelfFpAnimManager.GetAnimationState(animation) : null;

            hitFreezeTpAnimationCode = tpAnimation?.Animation.Code;
            hitFreezeFpAnimationCode = fpAnimation?.Animation.Code;
            hitFreezeRemainingMs = durationMs;

            tpAnimation?.TimeScale = 0;
            fpAnimation?.TimeScale = 0;
        }

        public void FinishHitFreeze()
        {
            if (hitFreezeRemainingMs == null) return;

            hitFreezeRemainingMs = null;

            var tpAnimation = TpAnimManager.Animator?.GetAnimationState(hitFreezeTpAnimationCode);
            var fpAnimation = SelfFpAnimManager.Animator?.GetAnimationState(hitFreezeFpAnimationCode);

            tpAnimation?.TimeScale = 1f;
            fpAnimation?.TimeScale = 1f;

            hitFreezeTpAnimationCode = hitFreezeFpAnimationCode = null;
        }

        public override void DidAttack(DamageSource source, EntityAgent targetEntity)
        {
            base.DidAttack(source, targetEntity);
            if (World is not IClientWorldAccessor world || world.Player.Entity != this) return;
            if (AnimManager is not PlayerAnimationManager animManager) return;
            if (HitFreezeRequestMs > 0) StartHitFreeze(animManager.lastRunningHeldHitAnimation, HitFreezeRequestMs);
            if (!animManager.IsHeldHitActive(1f)) return;
            if (!Properties.Client.AnimationsByMetaCode.TryGetValue(animManager.lastRunningHeldHitAnimation, out var animation)) return;
            var attr = animation.Attributes;
            if (attr == null || (!attr["damageAtFrame"].Exists && !(attr["obbStartFrame"].Exists && attr["obbEndFrame"].Exists))) return;
            world.AddCameraShake((source.Type == EnumDamageType.BluntAttack ? 0.35f : 0.25f) * hitShakeMultiplier);
            hitShakeMultiplier *= 0.5f;
        }

        public override void OnHurt(DamageSource damageSource, float damage)
        {
            if (damage > 0 && World != null && World.Side == EnumAppSide.Client && (World as IClientWorldAccessor).Player.Entity.EntityId == this.EntityId)
            {
                (World as IClientWorldAccessor).AddCameraShake(0.3f);
            }

            if (damage != 0 && World?.Side == EnumAppSide.Server)
            {
                bool heal = damageSource.Type == EnumDamageType.Heal;
                string msg;

                var player = World.PlayerByUid(PlayerUID) as IServerPlayer;
                string damageTypeLocalised = Lang.Get("damagetype-" + damageSource.Type.ToString().ToLowerInvariant());
                if (damageSource.Type == EnumDamageType.BluntAttack || damageSource.Type == EnumDamageType.PiercingAttack || damageSource.Type == EnumDamageType.SlashingAttack)
                {
                    msg = Lang.GetL(player.LanguageCode, heal ? "damagelog-heal-attack" : "damagelog-damage-attack", damage, damageTypeLocalised, damageSource.Source);
                } else
                {
                    msg = Lang.GetL(player.LanguageCode, heal ? "damagelog-heal" : "damagelog-damage", damage, damageTypeLocalised);
                }

                if (damageSource.Source == EnumDamageSource.Player)
                {
                    EntityPlayer eplr = damageSource.GetCauseEntity() as EntityPlayer;
                    msg = Lang.GetL(player.LanguageCode, heal ? "damagelog-heal-byplayer" : "damagelog-damage-byplayer", damage, World.PlayerByUid(eplr.PlayerUID).PlayerName);
                }

                if (damageSource.Source == EnumDamageSource.Entity)
                {
                    string creatureName = damageSource.GetCauseEntity().GetPrefixAndCreatureName(player.LanguageCode);
                    msg = Lang.GetL(player.LanguageCode, heal ? "damagelog-heal-byentity" : "damagelog-damage-byentity", damage, creatureName);
                }

                player.SendMessage(GlobalConstants.DamageLogChatGroup, msg, EnumChatType.Notification);
            }
        }

        public double RevivableIngameHoursLeft()
        {
            if (Alive) return -1;
            double deathTotalHours = WatchedAttributes.GetDouble("deathTotalHours", -9999);
            double hoursDead = Api.World.Calendar.TotalHours - deathTotalHours;
            double playerRevivableHourAmount = Api.World.Config.GetDecimal("playerRevivableHourAmount", 0.5);
            return playerRevivableHourAmount - hoursDead;
        }



        public override bool TryStopHandAction(bool forceStop, EnumItemUseCancelReason cancelReason = EnumItemUseCancelReason.ReleasedMouse)
        {
            if (controls.HandUse == EnumHandInteract.None || RightHandItemSlot?.Itemstack == null) return true;

            IPlayer player = World.PlayerByUid(PlayerUID);
            float secondsPassed = (World.ElapsedMilliseconds - controls.UsingBeginMS) / 1000f;

            controls.HandUse = RightHandItemSlot.Itemstack.Collectible.OnHeldUseCancel(secondsPassed, RightHandItemSlot, this, player.CurrentBlockSelection, player.CurrentEntitySelection, cancelReason);

            if (forceStop)
            {
                controls.HandUse = EnumHandInteract.None;
            }

            if (controls.HandUse == EnumHandInteract.None)
            {
                RightHandItemSlot.Itemstack.Collectible.OnHeldUseStop(secondsPassed, RightHandItemSlot, this, player.CurrentBlockSelection, player.CurrentEntitySelection, controls.HandUse);
            }

            return controls.HandUse == EnumHandInteract.None;
        }


        public override void WalkInventory(OnInventorySlot handler)
        {
            IPlayer player = World.PlayerByUid(PlayerUID);

            foreach (InventoryBase inv in player.InventoryManager.InventoriesOrdered)
            {
                if (inv.ClassName == GlobalConstants.creativeInvClassName) continue;
                if (!inv.HasOpened(player)) continue;

                int q = inv.Count;
                for (int i = 0; i < q; i++)
                {
                    if (!handler(inv[i])) return;
                }
            }
        }

        /// <summary>
        /// Sets the current player.
        /// </summary>
        public void SetCurrentlyControlledPlayer()
        {
            this.servercontrols = controls;
        }

        public override void OnCollideWithLiquid()
        {
            if (World?.PlayerByUid(PlayerUID)?.WorldData != null && World.PlayerByUid(PlayerUID).WorldData.CurrentGameMode != EnumGameMode.Spectator)
            {
                base.OnCollideWithLiquid();
            }
        }




        public override void TeleportToDouble(double x, double y, double z, Action onTeleported = null)
        {
            if (ignoreTeleportCall) return;
            ICoreServerAPI sapi = this.World.Api as ICoreServerAPI;
            if (sapi == null) return;
            ignoreTeleportCall = true;

            if (MountedOn != null)
            {
                if (MountedOn.Entity == null) TryUnmount();
                else
                {
                    MountedOn.Entity.TeleportToDouble(x,y,z, () =>
                    {
                        Onplrteleported(x, y, z, onTeleported, sapi);
                        onTeleported?.Invoke();
                    });
                    ignoreTeleportCall = false;
                    return;
                }
            }

            Teleporting = true;

           sapi.WorldManager.LoadChunkColumnPriority((int)x / GlobalConstants.ChunkSize, (int)z / GlobalConstants.ChunkSize, new ChunkLoadOptions()
           {
                OnLoaded = () =>
                {
                    Onplrteleported(x, y, z, onTeleported, sapi);
                    Teleporting = false;
                },
           });

            ignoreTeleportCall = false;
        }

        public void Onplrteleported(double x, double y, double z, Action onTeleported, ICoreServerAPI sapi)
        {
            int oldX = Pos.XInt;
            int oldZ = Pos.ZInt;
            Pos.SetPosWithDimension(x, y, z);
            PreviousServerPos.SetPos(-99, -99, -99);
            PositionBeforeFalling.Set(x, y, z);
            Pos.Motion.Set(0, 0, 0);
            sapi.Network.BroadcastEntityPacket(EntityId, (int)EntityServerPacketId.Teleport, SerializerUtil.Serialize(Pos.XYZ));
            UpdatePartitioning();
            IServerPlayer player = this.Player as IServerPlayer;
            int chunksize = GlobalConstants.ChunkSize;
            player.CurrentChunkSentRadius = 0;

            sapi.Event.RegisterCallback((bla) =>
            {
                if (player.ConnectionState == EnumClientState.Offline) return;

                if (!sapi.WorldManager.HasChunk((int)x / chunksize, (int)y / chunksize, (int)z / chunksize, player))
                {
                    sapi.WorldManager.SendChunk((int)x / chunksize, (int)y / chunksize, (int)z / chunksize, player, false);
                }

                // Oherwise we get an endlessly looping exception spam and break the server
                player.CurrentChunkSentRadius = 0;

            }, 50);

            WatchedAttributes.GetIntAndIncrement("positionVersionNumber", 0);
            WatchedAttributes.MarkAllDirty();       // Force sending of server position to the client (i.e. a full entity update packet) at the same time as sending the new positionVersionNumber
            if (oldX / GlobalConstants.ChunkSize != x / GlobalConstants.ChunkSize || oldZ / GlobalConstants.ChunkSize != z / GlobalConstants.ChunkSize)
            {
                if (player.ClientId != 0) sapi.Event.PlayerChunkTransition(player);    // ClientId will be 0 if not yet connected
            }
            onTeleported?.Invoke();
        }

        public void SetName(string name)
        {
            var tree = WatchedAttributes.GetTreeAttribute("nametag");
            if (tree == null) WatchedAttributes["nametag"] = new TreeAttribute();
            tree.SetString("name", name);
        }

        public override string GetInfoText()
        {
            StringBuilder sb = new StringBuilder();

            sb.Append(base.GetInfoText());

            if (!Alive)
            {
                sb.AppendLine(Lang.Get(Code.Domain + ":item-dead-creature-" + Code.Path));
            }
            else
            {
                sb.AppendLine(Lang.Get(Code.Domain + ":item-creature-" + Code.Path));
            }

            string charClass = WatchedAttributes.GetString("characterClass");

            if (Lang.HasTranslation("characterclass-" + charClass))
            {
                sb.AppendLine(Lang.Get("characterclass-" + charClass));
            }

            return sb.ToString();
        }

        public override void FromBytes(ref BinarySpanReader reader, bool forClient)
        {
            base.FromBytes(ref reader, forClient);

            walkSpeed = Stats.GetBlended("walkspeed");
        }

        public override void UpdateDebugAttributes()
        {
            base.UpdateDebugAttributes();

            string anims = "";
            int i = 0;
            foreach (string anim in OtherAnimManager.ActiveAnimationsByAnimCode.Keys)
            {
                if (i++ > 0) anims += ",";
                anims += anim;
            }

            i = 0;
            StringBuilder runninganims = new StringBuilder();
            if (OtherAnimManager.Animator != null)
            {
                foreach (var anim in OtherAnimManager.Animator.Animations)
                {
                    if (!anim.Active) continue;

                    if (i++ > 0) runninganims.Append(",");
                    runninganims.Append(anim.Animation.Code);
                }

                DebugAttributes.SetString("Other Active Animations", anims.Length > 0 ? anims : "-");
                DebugAttributes.SetString("Other Running Animations", runninganims.Length > 0 ? runninganims.ToString() : "-");
            }
        }

        public void ChangeDimension(int dim)
        {
            /*  Thought cloud:
             *      Both Server and Client
                    1. /Change dimension in the EntityPos
                    2. /Remove entity from chunk in old dimension, add to chunk in new dimension

                    Server only:
                    S3. /Corresponding change to Entity Partitioning   (basically do everything which happens on entity unload)
                    S4. stretch goal? update any AITask currently targeting this entity (it should stop chasing etc. immediately on next tick)
                        - AITaskTargetable - check IsTargetable every tick,
                    S5. Update chunk sending for that player (? may be unnecessary)
                    S6. Send update to other clients
                    S7. Do we need to force OTHER clients to run game.RemoveEntityRenderer(entity) or is changing the dimension + chunk enough?
                        - orrr change the frustum or renderdistance check (RenderEntity.cs line 56) - note renderdistance is horizontal

                    Client only:
                    C3. Client-side clear chunk occlusion?
                    C4. Any ChunkRenderer fixes? Certainly all chunk visibility needs to be updated
            */

            Pos.Dimension = dim;

            Api.Event.TriggerPlayerDimensionChanged(this.Player);


            long newchunkindex3d = Api.World.ChunkProvider.ChunkIndex3D(Pos);
            Api.World.UpdateEntityChunk(this, newchunkindex3d);
        }

        public bool CanPet(Entity byEntity)
        {
            return true;
        }
    }
}
