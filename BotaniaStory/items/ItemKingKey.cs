using BotaniaStory.entities;
using BotaniaStory.util;
using System;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace BotaniaStory.items
{
    public class ItemKingKey : Item
    {
        private const int MaxWeapons = 20;
        private const int CompactWeapons = 5;
        private const int ModeNormal = 0;
        private const int ModeCompact = 1;
        private const int FullSalvoManaCost = 100000;
        private const int ManaPerWeapon = FullSalvoManaCost / MaxWeapons;
        private const int CompactManaPerWeapon = FullSalvoManaCost / CompactWeapons;
        private const float SpawnInterval = 0.05f;
        private const string SpawnedAttribute = "kingKeyWeaponsSpawned";
        private const string ChargingAttribute = "kingKeyCharging";
        private const string UseStartCountAttribute = "kingKeyUseStartCount";
        private const string ChargeLimitAttribute = "kingKeyChargeLimit";
        private const string ChargeModeAttribute = "kingKeyChargeMode";
        private const string OwnerUidAttribute = "kingKeyOwnerUid";
        private const string OwnerNameAttribute = "kingKeyOwnerName";
        private const string ProjectileCode = "botaniastory:babylonweapon";
        private const string VisualCode = "botaniastory:babylonweaponvisual";
        private const string PortalCode = "botaniastory:babylonportal";

        private SkillItem[] toolModes;

        private static readonly string[] WeaponCodes =
        {
            "game:blade-falx-gold",
            "game:axe-felling-gold",
            "game:cleaver-gold",
            "game:hammer-gold",
            "game:hoe-gold",
            "game:knife-generic-gold",
            "game:pickaxe-gold",
            "game:prospectingpick-gold",
            "game:saw-gold",
            "game:scythe-gold",
            "game:shovel-gold",
            "game:spear-generic-ornategold"
        };


        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);

            if (api is not ICoreClientAPI capi) return;

            toolModes = new SkillItem[]
            {
                new SkillItem()
                {
                    Code = new AssetLocation("normal"),
                    Name = Lang.Get("botaniastory:kingkeymode-normal")
                }.WithIcon(capi, LoadModeIcon(capi, "botaniastory:textures/icons/kingkeymode_normal.svg", "game:textures/icons/heatmap.svg")),

                new SkillItem()
                {
                    Code = new AssetLocation("compact"),
                    Name = Lang.Get("botaniastory:kingkeymode-compact")
                }.WithIcon(capi, LoadModeIcon(capi, "botaniastory:textures/icons/kingkeymode_compact.svg", "game:textures/icons/rocks.svg"))
            };
        }

        public override void OnUnloaded(ICoreAPI api)
        {
            if (toolModes != null)
            {
                for (int i = 0; i < toolModes.Length; i++) toolModes[i]?.Dispose();
                toolModes = null;
            }

            base.OnUnloaded(api);
        }

        private LoadedTexture LoadModeIcon(ICoreClientAPI capi, string modPath, string fallbackPath)
        {
            AssetLocation loc = new AssetLocation(modPath);
            if (capi.Assets.TryGet(loc) == null) loc = new AssetLocation(fallbackPath);
            return capi.Gui.LoadSvgWithPadding(loc, 48, 48, 5, ColorUtil.WhiteArgb);
        }

        public override SkillItem[] GetToolModes(ItemSlot slot, IClientPlayer forPlayer, BlockSelection blockSel)
        {
            return toolModes;
        }

        public override int GetToolMode(ItemSlot slot, IPlayer byPlayer, BlockSelection blockSelection)
        {
            return slot?.Itemstack?.Attributes?.GetInt("toolMode", ModeNormal) ?? ModeNormal;
        }

        public override void SetToolMode(ItemSlot slot, IPlayer byPlayer, BlockSelection blockSelection, int toolMode)
        {
            if (slot?.Itemstack == null) return;
            if (IsCharging(slot.Itemstack)) return;

            slot.Itemstack.Attributes.SetInt("toolMode", toolMode == ModeCompact ? ModeCompact : ModeNormal);
            slot.MarkDirty();
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);

            int mode = inSlot?.Itemstack?.Attributes?.GetInt("toolMode", ModeNormal) ?? ModeNormal;
            string modeName = Lang.Get(mode == ModeCompact
                ? "botaniastory:kingkeymode-compact"
                : "botaniastory:kingkeymode-normal");

            dsc.AppendLine(Lang.Get("botaniastory:kingkeymode-current", modeName));
        }

        private static int GetWeaponLimit(int mode)
        {
            return mode == ModeCompact ? CompactWeapons : MaxWeapons;
        }

        public override void OnHeldInteractStart(
            ItemSlot slot,
            EntityAgent byEntity,
            BlockSelection blockSel,
            EntitySelection entitySel,
            bool firstEvent,
            ref EnumHandHandling handling)
        {
            handling = EnumHandHandling.PreventDefault;

            if (byEntity.World.Side != EnumAppSide.Server || slot?.Itemstack == null)
                return;

            if (!BindOrValidateOwner(slot, byEntity))
                return;

            int mode = GetToolMode(slot, (byEntity as EntityPlayer)?.Player, blockSel);
            int limit = GetWeaponLimit(mode);
            int spawned = CountChargingWeapons(byEntity, limit);

            slot.Itemstack.Attributes.SetBool(ChargingAttribute, true);
            slot.Itemstack.Attributes.SetInt(SpawnedAttribute, spawned);
            slot.Itemstack.Attributes.SetInt(UseStartCountAttribute, spawned);
            slot.Itemstack.Attributes.SetInt(ChargeLimitAttribute, limit);
            slot.Itemstack.Attributes.SetInt(ChargeModeAttribute, mode);
            slot.MarkDirty();
        }

        public override bool OnHeldInteractStep(
            float secondsUsed,
            ItemSlot slot,
            EntityAgent byEntity,
            BlockSelection blockSel,
            EntitySelection entitySel)
        {
            if (slot?.Itemstack == null)
                return false;

            if (byEntity.World.Side != EnumAppSide.Server)
                return true;

            if (!BindOrValidateOwner(slot, byEntity))
                return false;

            int spawned = slot.Itemstack.Attributes.GetInt(SpawnedAttribute, 0);
            int startCount = slot.Itemstack.Attributes.GetInt(UseStartCountAttribute, spawned);
            int mode = slot.Itemstack.Attributes.GetInt(ChargeModeAttribute, GetToolMode(slot, (byEntity as EntityPlayer)?.Player, blockSel));
            int limit = slot.Itemstack.Attributes.GetInt(ChargeLimitAttribute, GetWeaponLimit(mode));
            int wanted = GameMath.Clamp(startCount + (int)Math.Floor(secondsUsed / SpawnInterval) + 1, 0, limit);

            int manaPerWeapon = mode == ModeCompact ? CompactManaPerWeapon : ManaPerWeapon;

            while (spawned < wanted && spawned < limit)
            {
                if (!TryConsumeMana(byEntity, manaPerWeapon))
                    break;

                if (!SpawnWeapon(slot, byEntity, spawned, mode))
                    break;

                spawned++;
                slot.Itemstack.Attributes.SetInt(SpawnedAttribute, spawned);
                slot.MarkDirty();
            }

            return true;
        }

        public override void OnHeldInteractStop(
            float secondsUsed,
            ItemSlot slot,
            EntityAgent byEntity,
            BlockSelection blockSel,
            EntitySelection entitySel)
        {
            FinishCharge(slot, byEntity);
        }

        public override bool OnHeldInteractCancel(
            float secondsUsed,
            ItemSlot slot,
            EntityAgent byEntity,
            BlockSelection blockSel,
            EntitySelection entitySel,
            EnumItemUseCancelReason cancelReason)
        {
            FinishCharge(slot, byEntity);
            return true;
        }

        private bool SpawnWeapon(ItemSlot keySlot, EntityAgent player, int index, int mode)
        {
            EntityProperties type = player.World.GetEntityType(new AssetLocation(ProjectileCode));
            if (type == null)
            {
                player.World.Logger.Warning("[botaniastory] KingKey: entity type {0} not found", ProjectileCode);
                return false;
            }

            Entity entity = player.World.ClassRegistry.CreateEntity(type);
            if (entity is not EntityBabylonWeapon weapon)
            {
                player.World.Logger.Warning("[botaniastory] KingKey: {0} is not EntityBabylonWeapon", ProjectileCode);
                return false;
            }

            Vec3d spawnPos = GetWeaponPosition(player, index, mode);
            ItemStack projectileStack = GetRandomWeaponStack(player.World);
            if (projectileStack == null)
            {
                player.World.Logger.Warning("[botaniastory] KingKey: no valid projectile item was found");
                return false;
            }

            weapon.OwnerEntityId = player.EntityId;
            weapon.DelayIndex = index;
            weapon.IsCharging = true;
            weapon.FiredBy = player;
            weapon.ProjectileStack = projectileStack;
            weapon.WeaponStack = keySlot.Itemstack.Clone();
            weapon.Damage = 15f;
            weapon.DamageTier = 4;
            weapon.DamageType = EnumDamageType.PiercingAttack;
            weapon.IgnoreInvFrames = true;
            weapon.DropOnImpactChance = 0f;
            weapon.DamageStackOnImpact = false;
            weapon.Collectible = false;
            weapon.Weight = 0f;

            weapon.Pos.SetPos(spawnPos);
            weapon.Pos.Yaw = player.Pos.Yaw;
            weapon.Pos.Pitch = player.Pos.Pitch;
            weapon.Pos.Motion.Set(0, 0, 0);
            weapon.PreInitialize();

            player.World.SpawnEntity(weapon);

            SpawnWeaponVisual(player.World, weapon, projectileStack, spawnPos);
            SpawnPortal(player.World, weapon, spawnPos);

            player.World.PlaySoundAt(
                new AssetLocation("botaniastory:sounds/babylonspawn"),
                spawnPos.X,
                spawnPos.Y,
                spawnPos.Z,
                null,
                true,
                32f,
                1f
            );

            return true;
        }

        private void SpawnWeaponVisual(
            IWorldAccessor world,
            EntityBabylonWeapon weapon,
            ItemStack stack,
            Vec3d spawnPos)
        {
            EntityProperties type = world.GetEntityType(new AssetLocation(VisualCode));
            if (type == null)
            {
                world.Logger.Warning("[botaniastory] KingKey: entity type {0} not found", VisualCode);
                return;
            }

            Entity entity = world.ClassRegistry.CreateEntity(type);
            if (entity is not EntityBabylonWeaponVisual visual)
            {
                world.Logger.Warning("[botaniastory] KingKey: {0} is not EntityBabylonWeaponVisual", VisualCode);
                return;
            }

            visual.ParentProjectileId = weapon.EntityId;
            visual.Itemstack = stack.Clone();
            visual.Pos.SetPos(spawnPos);
            visual.Pos.Yaw = weapon.Pos.Yaw;
            visual.Pos.Pitch = weapon.Pos.Pitch;
            visual.Pos.Motion.Set(0, 0, 0);

            world.SpawnEntity(visual);
        }

        private void SpawnPortal(
            IWorldAccessor world,
            EntityBabylonWeapon weapon,
            Vec3d spawnPos)
        {
            EntityProperties type = world.GetEntityType(new AssetLocation(PortalCode));
            if (type == null)
            {
                world.Logger.Warning("[botaniastory] KingKey: entity type {0} not found", PortalCode);
                return;
            }

            Entity entity = world.ClassRegistry.CreateEntity(type);
            if (entity is not EntityBabylonPortal portal)
            {
                world.Logger.Warning("[botaniastory] KingKey: {0} is not EntityBabylonPortal", PortalCode);
                return;
            }

            portal.ParentProjectileId = weapon.EntityId;
            portal.Pos.SetPos(spawnPos.X, spawnPos.Y - 0.5, spawnPos.Z);
            portal.Pos.Yaw = weapon.Pos.Yaw;
            portal.Pos.Motion.Set(0, 0, 0);

            world.SpawnEntity(portal);
        }

        private void FinishCharge(ItemSlot slot, EntityAgent player)
        {
            if (player?.World?.Side != EnumAppSide.Server || slot?.Itemstack == null)
                return;

            if (!IsOwner(slot.Itemstack, player))
                return;

            int spawned = slot.Itemstack.Attributes.GetInt(SpawnedAttribute, 0);
            int mode = slot.Itemstack.Attributes.GetInt(ChargeModeAttribute, GetToolMode(slot, (player as EntityPlayer)?.Player, null));
            int limit = slot.Itemstack.Attributes.GetInt(ChargeLimitAttribute, GetWeaponLimit(mode));
            if (spawned < limit)
                return;

            slot.Itemstack.Attributes.SetBool(ChargingAttribute, false);
            slot.Itemstack.Attributes.SetInt(SpawnedAttribute, 0);
            slot.Itemstack.Attributes.SetInt(UseStartCountAttribute, 0);
            slot.Itemstack.Attributes.RemoveAttribute(ChargeLimitAttribute);
            slot.Itemstack.Attributes.RemoveAttribute(ChargeModeAttribute);
            slot.MarkDirty();

            ReleaseWeapons(player);
        }

        private void ReleaseWeapons(EntityAgent player)
        {
            Entity[] entities = player.World.GetEntitiesAround(
                player.Pos.XYZ,
                32f,
                32f,
                entity => entity is EntityBabylonWeapon weapon &&
                          weapon.OwnerEntityId == player.EntityId &&
                          weapon.IsCharging
            );

            foreach (Entity entity in entities)
            {
                if (entity is EntityBabylonWeapon weapon)
                {
                    weapon.Release();
                }
            }
        }

        private Vec3d GetWeaponPosition(EntityAgent player, int index, int mode)
        {
            Vec3f view = player.Pos.GetViewVector();
            Vec3d look = new Vec3d(view.X, view.Y, view.Z);
            look.Y = 0;

            if (look.LengthSq() < 0.0001)
            {
                look.Set(0, 0, 1);
            }
            else
            {
                look.Normalize();
            }

            if (mode == ModeCompact)
            {
                return GetCompactWeaponPosition(player, look, index);
            }

            int row = index / 5;
            int column = index % 5;

            Vec3d basePos = player.Pos.XYZ.AddCopy(
                -look.X * 2,
                1.6 + row * 0.1,
                -look.Z * 2
            );

            double angle = column * Math.PI / 4.0 - Math.PI / 2.0;
            double radius = row * 3.5 + 5.0;

            Vec3d right = new Vec3d(-look.Z, 0, look.X);
            double side = Math.Sin(angle) * radius;
            double up = Math.Abs(Math.Cos(angle)) * radius;

            return basePos.AddCopy(
                right.X * side,
                up,
                right.Z * side
            );
        }

        private Vec3d GetCompactWeaponPosition(EntityAgent player, Vec3d look, int index)
        {
            Vec3d right = new Vec3d(-look.Z, 0, look.X);
            Vec3d center = player.Pos.XYZ.AddCopy(
                look.X * 1.35,
                1.9,
                look.Z * 1.35
            );

            double spacing = 0.75;
            double side = 0;
            double up = 0;

            switch (index)
            {
                case 1:
                    side = -spacing;
                    break;
                case 2:
                    side = spacing;
                    break;
                case 3:
                    up = spacing;
                    break;
                case 4:
                    up = -spacing;
                    break;
            }

            return center.AddCopy(
                right.X * side,
                up,
                right.Z * side
            );
        }

        private ItemStack GetRandomWeaponStack(IWorldAccessor world)
        {
            int start = world.Rand.Next(WeaponCodes.Length);

            for (int i = 0; i < WeaponCodes.Length; i++)
            {
                string code = WeaponCodes[(start + i) % WeaponCodes.Length];
                Item item = world.GetItem(new AssetLocation(code));
                if (item != null)
                {
                    return new ItemStack(item);
                }
            }

            Item fallback = world.GetItem(new AssetLocation("game:arrow-gold"));
            return fallback == null ? null : new ItemStack(fallback);
        }

        public static bool IsCharging(ItemStack stack)
        {
            return stack?.Attributes?.GetBool(ChargingAttribute, false) == true;
        }

        private int CountChargingWeapons(EntityAgent player, int limit)
        {
            int count = 0;

            Entity[] entities = player.World.GetEntitiesAround(
                player.Pos.XYZ,
                32f,
                32f,
                entity => entity is EntityBabylonWeapon weapon &&
                          weapon.OwnerEntityId == player.EntityId &&
                          weapon.IsCharging
            );

            foreach (Entity entity in entities)
            {
                if (entity is EntityBabylonWeapon)
                    count++;
            }

            return Math.Min(count, limit);
        }

        private bool BindOrValidateOwner(ItemSlot slot, EntityAgent byEntity)
        {
            if (byEntity is not EntityPlayer playerEntity || playerEntity.Player == null)
                return false;

            string uid = slot.Itemstack.Attributes.GetString(OwnerUidAttribute, null);
            if (!string.IsNullOrEmpty(uid))
                return uid == playerEntity.Player.PlayerUID;

            slot.Itemstack.Attributes.SetString(OwnerUidAttribute, playerEntity.Player.PlayerUID);
            slot.Itemstack.Attributes.SetString(OwnerNameAttribute, playerEntity.Player.PlayerName);
            slot.MarkDirty();
            return true;
        }

        private bool IsOwner(ItemStack stack, EntityAgent byEntity)
        {
            if (byEntity is not EntityPlayer playerEntity || playerEntity.Player == null)
                return false;

            string uid = stack.Attributes.GetString(OwnerUidAttribute, null);
            return !string.IsNullOrEmpty(uid) && uid == playerEntity.Player.PlayerUID;
        }

        private bool TryConsumeMana(EntityAgent player, int amount)
        {
            return ManaHelper.TryConsumeMana(player, amount);
        }
    }
}
