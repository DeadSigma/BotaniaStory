using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace BotaniaStory.items
{
    public class ItemGaiaLootDice : Item
    {
        private static readonly string[] RuneTypes =
        {
            "water",
            "fire",
            "earth",
            "air",
            "mana",
            "spring",
            "summer",
            "autumn",
            "winter",
            "envy",
            "gluttony",
            "greed",
            "lust",
            "pride",
            "sloth",
            "wrath"
        };

        public override void OnHeldInteractStart(
            ItemSlot slot,
            EntityAgent byEntity,
            BlockSelection blockSel,
            EntitySelection entitySel,
            bool firstEvent,
            ref EnumHandHandling handling)
        {
            handling = EnumHandHandling.PreventDefaultAction;

            if (!firstEvent || byEntity?.World?.Side != EnumAppSide.Server)
                return;

            EntityPlayer playerEntity = byEntity as EntityPlayer;
            IPlayer player = playerEntity?.Player;

            if (player == null || slot?.Itemstack == null)
                return;

            ItemStack reward = RollReward(byEntity.World);
            if (reward == null)
                return;

            if (player.WorldData?.CurrentGameMode != EnumGameMode.Creative)
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }

            if (!player.InventoryManager.TryGiveItemstack(reward, true))
            {
                byEntity.World.SpawnItemEntity(
                    reward,
                    new Vec3d(
                        byEntity.Pos.X,
                        byEntity.Pos.Y + 0.8,
                        byEntity.Pos.Z
                    ),
                    new Vec3d(0, 0.08, 0)
                );
            }

            SpawnOpenEffects(byEntity.World, byEntity);

            byEntity.World.PlaySoundAt(
                new AssetLocation(
                    "botaniastory",
                    "sounds/gaialootdice-open"
                ),
                byEntity,
                null,
                false,
                24f,
                0.9f
            );
        }

        private static ItemStack RollReward(IWorldAccessor world)
        {
            double roll = world.Rand.NextDouble();

            // Пока существует один артефакт, почти половина пула отдана ему
            if (roll < 0.45)
            {
                return CreateStack(
                    world,
                    "botaniastory:kingkey",
                    1
                );
            }

            if (roll < 0.55)
            {
                return CreateStack(
                    world,
                    "game:ingot-terrasteel",
                    1
                );
            }

            if (roll < 0.75)
            {
                return CreateStack(
                    world,
                    "botaniastory:gaiaspirit",
                    world.Rand.Next(6, 11)
                );
            }

            if (roll < 0.85)
            {
                return CreateStack(
                    world,
                    "botaniastory:overgrowthseed",
                    world.Rand.Next(2, 5)
                );
            }

            string rune =
                RuneTypes[world.Rand.Next(RuneTypes.Length)];

            return CreateStack(
                world,
                "botaniastory:rune-" + rune,
                world.Rand.Next(3, 7)
            );
        }

        private static ItemStack CreateStack(
            IWorldAccessor world,
            string code,
            int quantity)
        {
            Item item = world.GetItem(new AssetLocation(code));

            if (item != null)
            {
                return new ItemStack(item, quantity);
            }

            world.Logger.Warning(
                "[BotaniaStory] Gaia loot dice reward not found: {0}",
                code
            );

            Item fallback =
                world.GetItem(
                    new AssetLocation("botaniastory:gaiaspirit")
                );

            return fallback != null
                ? new ItemStack(fallback, 4)
                : null;
        }

        private static void SpawnOpenEffects(
            IWorldAccessor world,
            EntityAgent byEntity)
        {
            Vec3d minPos = new Vec3d(
                byEntity.Pos.X - 0.35,
                byEntity.Pos.Y + 0.65,
                byEntity.Pos.Z - 0.35
            );

            Vec3d maxPos = new Vec3d(
                byEntity.Pos.X + 0.35,
                byEntity.Pos.Y + 1.75,
                byEntity.Pos.Z + 0.35
            );

            world.SpawnParticles(
                34f,
                ColorUtil.ToRgba(255, 210, 80, 255),
                minPos,
                maxPos,
                new Vec3f(-0.12f, 0.05f, -0.12f),
                new Vec3f(0.12f, 0.38f, 0.12f),
                0.9f,
                -0.08f,
                0.18f,
                EnumParticleModel.Quad
            );

            world.SpawnParticles(
                18f,
                ColorUtil.ToRgba(255, 255, 210, 70),
                minPos,
                maxPos,
                new Vec3f(-0.08f, 0.08f, -0.08f),
                new Vec3f(0.08f, 0.28f, 0.08f),
                0.65f,
                -0.04f,
                0.11f,
                EnumParticleModel.Cube
            );
        }
    }
}
