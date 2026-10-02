using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace BotaniaStory.entities
{
    public class EntityBabylonWeaponVisual : EntityItem
    {
        private float missingParentTime;

        public override bool ApplyGravity => false;

        public long ParentProjectileId
        {
            get => WatchedAttributes.GetLong("parentProjectileId", 0);
            set => WatchedAttributes.SetLong("parentProjectileId", value);
        }

        public override bool CanCollect(Entity byEntity)
        {
            return false;
        }

        public override void OnGameTick(float dt)
        {
            // На клиенте сохраняется штатная интерполяция EntityItem
            if (World.Side == EnumAppSide.Client)
            {
                base.OnGameTick(dt);
            }

            Entity parent = World.GetEntityById(ParentProjectileId);

            if (parent is not EntityBabylonWeapon weapon || !weapon.Alive)
            {
                missingParentTime += dt;

                if (World.Side == EnumAppSide.Server)
                {
                    DespawnVisual();
                }
                else if (missingParentTime > 1f)
                {
                    Die(EnumDespawnReason.Expire);
                }

                return;
            }

            missingParentTime = 0f;

            Pos.SetPos(weapon.Pos.X, weapon.Pos.Y, weapon.Pos.Z);
            Pos.Yaw = weapon.Pos.Yaw;
            Pos.Pitch = weapon.Pos.Pitch;
            Pos.Roll = weapon.Pos.Roll;

            // Скорость копируется - клиент получает движение даже между синхронизациями позиции
            Pos.Motion.Set(
                weapon.Pos.Motion.X,
                weapon.Pos.Motion.Y,
                weapon.Pos.Motion.Z
            );
        }

        private void DespawnVisual()
        {
            if (World is IServerWorldAccessor serverWorld)
            {
                serverWorld.DespawnEntity(
                    this,
                    new EntityDespawnData
                    {
                        Reason = EnumDespawnReason.Expire
                    }
                );
            }
            else
            {
                Die(EnumDespawnReason.Expire);
            }
        }
    }
}
