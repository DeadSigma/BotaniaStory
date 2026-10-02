using BotaniaStory.items;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace BotaniaStory.entities
{
    public class EntityBabylonWeapon : EntityProjectile
    {
        private const float ProjectileSpeed = 0.65f;
        private const float ReleaseDelay = 0.05f;
        private const float MaxLifetime = 10f;

        private float delayLeft;
        private float flightTime;
        private bool launched;
        private bool exploded;

        public override bool ApplyGravity => false;
        public override bool CanCollect(Entity byEntity) => false;

        protected override void ApplyModifiers(ref float damage, Entity target)
        {
            // Урон Ключа не зависит от характеристик дальнего оружия
        }

        public long OwnerEntityId
        {
            get => WatchedAttributes.GetLong("ownerEntityId", 0);
            set => WatchedAttributes.SetLong("ownerEntityId", value);
        }

        public int DelayIndex
        {
            get => WatchedAttributes.GetInt("delayIndex", 0);
            set => WatchedAttributes.SetInt("delayIndex", value);
        }

        public bool IsCharging
        {
            get => WatchedAttributes.GetBool("charging", false);
            set => WatchedAttributes.SetBool("charging", value);
        }

        public void Release()
        {
            if (World?.Side != EnumAppSide.Server || !IsCharging)
                return;

            BeginRelease();
        }

        public override void OnGameTick(float dt)
        {
            EntityPlayer owner = World.GetEntityById(OwnerEntityId) as EntityPlayer;

            if (World.Side == EnumAppSide.Server && (owner == null || !owner.Alive))
            {
                Die(EnumDespawnReason.Expire);
                return;
            }

            if (IsCharging)
            {
                if (World.Side == EnumAppSide.Server && !OwnerStillCharging(owner))
                {
                    BeginRelease();
                }
                else
                {
                    Pos.Motion.Set(0, 0, 0);
                    return;
                }
            }

            if (World.Side == EnumAppSide.Server && !launched)
            {
                delayLeft -= dt;
                if (delayLeft > 0)
                {
                    Pos.Motion.Set(0, 0, 0);
                    return;
                }

                Launch(owner);
            }

            base.OnGameTick(dt);

            if (World.Side != EnumAppSide.Server)
                return;

            flightTime += dt;

            if (Stuck || EntityHit)
            {
                Explode();
                return;
            }

            if (flightTime >= MaxLifetime)
            {
                Die(EnumDespawnReason.Expire);
            }
        }

        private bool OwnerStillCharging(EntityPlayer owner)
        {
            ItemStack stack = owner?.Player?.InventoryManager?.ActiveHotbarSlot?.Itemstack;
            return stack?.Item is ItemKingKey && ItemKingKey.IsCharging(stack);
        }

        private void BeginRelease()
        {
            IsCharging = false;
            delayLeft = DelayIndex * ReleaseDelay;
            WatchedAttributes.MarkAllDirty();
        }

        private void Launch(EntityPlayer owner)
        {
            Vec3d look = new Vec3d(0, 0, 1);

            if (owner != null)
            {
                Vec3f view = owner.Pos.GetViewVector();
                look.Set(view.X, view.Y, view.Z);
            }

            if (look.LengthSq() < 0.0001)
            {
                look.Set(0, 0, 1);
            }
            else
            {
                look.Normalize();
            }

            Vec3d target = owner == null
                ? Pos.XYZ.AddCopy(look.X * 64, look.Y * 64, look.Z * 64)
                : owner.Pos.XYZ.AddCopy(0, 1.6, 0).AddCopy(
                    look.X * 64,
                    look.Y * 64,
                    look.Z * 64
                );

            Vec3d direction = target.SubCopy(Pos.XYZ);
            if (direction.LengthSq() < 0.0001)
            {
                direction.Set(look.X, look.Y, look.Z);
            }
            else
            {
                direction.Normalize();
            }

            Stuck = false;
            Pos.Motion.Set(
                direction.X * ProjectileSpeed,
                direction.Y * ProjectileSpeed,
                direction.Z * ProjectileSpeed
            );

            launched = true;

            World.PlaySoundAt(
                new AssetLocation("botaniastory:sounds/babylonattack"),
                Pos.X,
                Pos.Y,
                Pos.Z,
                null,
                true,
                32f,
                2f
            );
        }

        private void Explode()
        {
            if (exploded || World.Side != EnumAppSide.Server)
                return;

            exploded = true;

            string playerUid = null;
            Entity owner = World.GetEntityById(OwnerEntityId);
            if (owner is EntityPlayer playerEntity)
            {
                playerUid = playerEntity.Player?.PlayerUID;
            }

            if (World is IServerWorldAccessor serverWorld)
            {
                // Блоки не разрушаются взрывом
                serverWorld.CreateExplosion(
                    Pos.AsBlockPos,
                    EnumBlastType.EntityBlast,
                    0,
                    10,
                    0,
                    playerUid
                );
            }

            Die(EnumDespawnReason.Expire);
        }
    }
}
