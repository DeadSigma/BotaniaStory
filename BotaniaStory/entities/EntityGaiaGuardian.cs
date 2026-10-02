using System;
using System.Reflection;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using BotaniaStory.entities.ai;
using System.Collections.Generic;

namespace BotaniaStory.entities
{
    public class EntityGaiaGuardian : EntityHumanoid, IHarvestableDrops
    {
        // Радиус арены от точки спавна 
        public const float ArenaRadius = 12f;
        public const float GaiaIIHealthMultiplier = 2.0f;
        public const float GaiaIIDamageMultiplier = 2.0f;
        public const float MaxDamagePerHit = 0f;          // 0 = без капа урона за удар (удобно для тестирования)
        public const bool AllowCreativeParticipants = true;   // Creative может участвовать в ритуале и тестировать бой
        public const float BirthDurationSeconds = 6f;     // фаза рождения: бессмертна, не атакует, копит силу

        private const float PlayerHardClampBuffer = 1.0f;   // с какого выхода за кромку жёстко возвращать
        private const float PlayerConfineMargin = 5.0f;     // дальше этого игрока не трогает
        private const float PlayerClampReturnDepth = 0.5f;  // насколько внутрь от кромки ставить игрока

        private const float BossMusicRange = 60f;
        private MusicTrack bossMusicTrack;
        private long bossMusicStartLoadingMs;
        private long bossMusicHandlerId;
        // Ритуал сбрасывается, если в арене нет живых игроков дольше этого времени (смерть/уход)
        private const float RitualAbandonSeconds = 1f;

        private float minionScanTimer = 0f;
        private float playerConfineScanTimer = 0f;
        private float minionConfineScanTimer = 0f;
        private float ritualCheckTimer = 0f;
        private float projectileBarrierScanTimer = 0f;

        private const float PlayerConfineScanInterval = 0.10f;
        private const float MinionConfineScanInterval = 0.25f;
        private const float RitualCheckInterval = 0.25f;
        private const float ProjectileBarrierScanInterval = 0.05f;

        private const string RitualParticipantsAttribute = "gaiaRitualParticipants";
        private const string PlayerDamageAttribute = "gaiaPlayerDamage";
        private const string TrueKillerAttribute = "gaiaTrueKillerUid";
        private const float LootContributionRequiredShare = 0.30f;
        private const string PixieDamageBudgetPrefix = "gaiaPixieDamageBudget-";
        private static readonly string[] GaiaRuneTypes =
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
        private HashSet<string> ritualParticipantUids;
        private int cachedIdealArenaColumns = -1;

        private bool confineErrorLogged = false;
        private bool aiSuppressErrorLogged = false;
        private float noPlayerTimer = 0f;
        private bool arenaSupportErrorLogged = false;
        private const float RageEnterDestroyedPercent = 0.40f;
        private const float RageExitDestroyedPercent = 0.35f;

        private const float RageArenaScanInterval = 1.0f;

        private float rageArenaScanTimer = 0f;
        private bool rageScanErrorLogged = false;
        private AiTaskGaiaTeleport gaiaTeleportTask;
        private int GaiaLevel =>
    Math.Max(
        1,
        WatchedAttributes.GetInt(
            "gaiaLevel",
            1
        )
    );

        private bool IsGaiaII =>
            GaiaLevel >= 2;

        public override void Initialize(EntityProperties properties, ICoreAPI api, long InChunkIndex3d)
        {
            base.Initialize(properties, api, InChunkIndex3d);

            if (api.Side == EnumAppSide.Server)
            {
                WatchedAttributes.SetFloat("fallDamageMultiplier", 0f);
                RemoveDespawnBehavior();

                var tm = GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
                if (tm != null)
                {
                    tm.OnShouldExecuteTask += task => WatchedAttributes.GetFloat("gaiaBirthTimer", 0f) <= 0f;
                }
            }
            else if (api.Side == EnumAppSide.Client)
            {
                WatchedAttributes.RegisterModifiedListener("entityDead", () =>
                {
                    if (WatchedAttributes.GetInt("entityDead", 0) != 0)
                    {
                        DisposeBossMusic();
                    }
                });
            }
        }

        public override void OnEntityDespawn(EntityDespawnData despawn)
        {
            base.OnEntityDespawn(despawn);

            if (World.Side == EnumAppSide.Client)
            {
                DisposeBossMusic();
            }
        }

        private ICoreClientAPI ClientApi => Api as ICoreClientAPI;

        private bool ShouldBossMusicPlay(ICoreClientAPI capi)
        {
            EntityPlayer player = capi?.World.Player?.Entity;

            if (player == null || !player.Alive || !Alive)
                return false;

            return IsInsideRitualArena(
                player,
                PlayerHardClampBuffer + 0.5f
            );
        }

        private void StartBossMusic()
        {
            ICoreClientAPI capi = ClientApi;
            if (capi == null || !ShouldBossMusicPlay(capi)) return;
            if (bossMusicTrack != null) return;

            IMusicTrack currentTrack = capi.CurrentMusicTrack;
            if (currentTrack != null)
            {
                currentTrack.FadeOut(0.25f);
            }

            bossMusicStartLoadingMs = capi.World.ElapsedMilliseconds;

            bossMusicTrack = capi.StartTrack(
                new AssetLocation("game", "music/theresonancearchives-eidolon"),
                99f,
                EnumSoundType.MusicGlitchunaffected,
                OnBossMusicLoaded
            );

            if (bossMusicTrack != null)
            {
                bossMusicTrack.Priority = 99f;
                bossMusicTrack.ForceActive = true;
            }
        }

        private void OnBossMusicLoaded(ILoadedSound sound)
        {
            ICoreClientAPI capi = ClientApi;
            MusicTrack loadingTrack = bossMusicTrack;

            if (capi == null || loadingTrack == null)
            {
                sound?.Dispose();
                return;
            }

            if (sound == null) return;

            sound.SetLooping(true);
            loadingTrack.Sound = sound;
            loadingTrack.ManualDispose = true;

            long passedMs =
                capi.World.ElapsedMilliseconds -
                bossMusicStartLoadingMs;

            bossMusicHandlerId = capi.Event.RegisterCallback(_ =>
            {
                bossMusicHandlerId = 0;

                if (sound.IsDisposed) return;

                if (bossMusicTrack != loadingTrack ||
                    !ShouldBossMusicPlay(capi))
                {
                    loadingTrack.ForceActive = false;
                    loadingTrack.Stop();
                    sound.Dispose();

                    if (bossMusicTrack == loadingTrack)
                    {
                        bossMusicTrack = null;
                    }

                    return;
                }

                EntityPlayer player = capi.World.Player?.Entity;
                if (player != null)
                {
                    float distance =
                        (float)Pos.DistanceTo(player.Pos);

                    sound.SetVolume(
                        Math.Max(
                            0f,
                            1f - distance / BossMusicRange
                        )
                    );
                }

                sound.Start();
                loadingTrack.loading = false;
            }, (int)Math.Max(0, 500 - passedMs));
        }

        private void StopBossMusic()
        {
            ICoreClientAPI capi = ClientApi;
            if (capi == null) return;

            if (bossMusicHandlerId != 0)
            {
                capi.Event.UnregisterCallback(bossMusicHandlerId);
                bossMusicHandlerId = 0;
            }

            MusicTrack track = bossMusicTrack;
            bossMusicTrack = null;

            if (track == null) return;

            track.ForceActive = false;
            track.Stop();

            if (track.Sound != null && !track.Sound.IsDisposed)
            {
                track.Sound.Dispose();
            }
        }

        private void DisposeBossMusic()
        {
            StopBossMusic();
        }

        private void UpdateBossMusic()
        {
            ICoreClientAPI capi = ClientApi;

            if (capi == null || !ShouldBossMusicPlay(capi))
            {
                StopBossMusic();
                return;
            }

            StartBossMusic();

            EntityPlayer player = capi.World.Player?.Entity;
            ILoadedSound sound = bossMusicTrack?.Sound;

            if (player == null || sound == null || sound.IsDisposed)
                return;

            float distance =
                (float)Pos.DistanceTo(player.Pos);

            float volume =
                Math.Max(
                    0f,
                    1f - distance / BossMusicRange
                );

            sound.SetVolume(volume);
        }

        private void RemoveDespawnBehavior()
        {
            var behaviors = SidedProperties?.Behaviors;
            if (behaviors == null) return;
            for (int i = behaviors.Count - 1; i >= 0; i--)
            {
                if (behaviors[i].PropertyName() == "despawn")
                    behaviors.RemoveAt(i);
            }
        }

        public override void OnEntitySpawn()
        {
            base.OnEntitySpawn();
            if (World.Side == EnumAppSide.Server)
            {
                SaveSpawnCenter();
                CaptureRitualParticipants(force: true);
                cachedIdealArenaColumns =
                    AiTaskGaiaTeleport.CountIdealArenaColumns(this);

                // Фаза рождения.
                WatchedAttributes.SetFloat(
                    "gaiaBirthTimer",
                    BirthDurationSeconds
                );

                Controls.IsFlying = true;

                Pos.Motion.X = 0;
                Pos.Motion.Y = 0;
                Pos.Motion.Z = 0;

                // проверяем разрушенность арены сразу при спавне.
                InitializeRageModeOnSpawn();

                ApplyHealthScaling();
                ApplyDamageScaling();
            }
        }

        public override void OnEntityLoaded()
        {
            base.OnEntityLoaded();
            if (World.Side == EnumAppSide.Server)
            {
                SaveSpawnCenter();
                CaptureRitualParticipants(force: false);
                cachedIdealArenaColumns =
                    AiTaskGaiaTeleport.CountIdealArenaColumns(this);
                ApplyDamageScaling();
            }
        }

        private void SaveSpawnCenter()
        {
            if (!WatchedAttributes.HasAttribute("gaiaSpawnPosX"))
            {
                WatchedAttributes.SetDouble("gaiaSpawnPosX", Pos.X);
                WatchedAttributes.SetDouble("gaiaSpawnPosY", Pos.Y);
                WatchedAttributes.SetDouble("gaiaSpawnPosZ", Pos.Z);
            }
        }

        // Участники фиксируются один раз в момент появления Гайи.
        // Игрок, который пришёл смотреть бой уже после старта, участником не становится.
        private void CaptureRitualParticipants(bool force)
        {
            if (!force && WatchedAttributes.HasAttribute(RitualParticipantsAttribute))
            {
                EnsureRitualParticipantCache();
                return;
            }

            HashSet<string> participants =
                new HashSet<string>(StringComparer.Ordinal);

            double cx = WatchedAttributes.GetDouble("gaiaSpawnPosX", Pos.X);
            double cz = WatchedAttributes.GetDouble("gaiaSpawnPosZ", Pos.Z);
            double radiusSq = ArenaRadius * ArenaRadius;

            IPlayer[] all = World.AllOnlinePlayers;
            if (all != null)
            {
                foreach (IPlayer player in all)
                {
                    EntityPlayer pe = player?.Entity;
                    if (pe == null || !pe.Alive)
                        continue;

                    EnumGameMode mode =
                        player.WorldData?.CurrentGameMode ?? EnumGameMode.Survival;

                    if (mode == EnumGameMode.Spectator ||
                        (!AllowCreativeParticipants && mode == EnumGameMode.Creative))
                    {
                        continue;
                    }

                    if (pe.Pos.Dimension != Pos.Dimension)
                        continue;

                    double dx = pe.Pos.X - cx;
                    double dz = pe.Pos.Z - cz;

                    if (dx * dx + dz * dz > radiusSq)
                        continue;

                    if (!string.IsNullOrEmpty(player.PlayerUID))
                    {
                        participants.Add(player.PlayerUID);
                    }
                }
            }

            ritualParticipantUids = participants;

            string[] ordered = new string[participants.Count];
            participants.CopyTo(ordered);
            Array.Sort(ordered, StringComparer.Ordinal);

            WatchedAttributes.SetString(
                RitualParticipantsAttribute,
                string.Join("\n", ordered)
            );

            WatchedAttributes.SetInt(
                "gaiaPlayerCount",
                Math.Max(1, participants.Count)
            );
        }

        private void EnsureRitualParticipantCache()
        {
            if (ritualParticipantUids != null)
                return;

            ritualParticipantUids =
                new HashSet<string>(StringComparer.Ordinal);

            string raw = WatchedAttributes.GetString(
                RitualParticipantsAttribute,
                string.Empty
            );

            if (string.IsNullOrEmpty(raw))
                return;

            string[] uids = raw.Split(
                new[] { '\n' },
                StringSplitOptions.RemoveEmptyEntries
            );

            foreach (string uid in uids)
            {
                ritualParticipantUids.Add(uid);
            }
        }

        public bool IsRitualParticipant(IPlayer player)
        {
            if (player == null || string.IsNullOrEmpty(player.PlayerUID))
                return false;

            EnsureRitualParticipantCache();
            return ritualParticipantUids.Contains(player.PlayerUID);
        }

        public bool IsInsideRitualArena(EntityPlayer player, float margin = 0f)
        {
            if (player == null || player.Pos.Dimension != Pos.Dimension)
                return false;

            double cx = WatchedAttributes.GetDouble("gaiaSpawnPosX", Pos.X);
            double cz = WatchedAttributes.GetDouble("gaiaSpawnPosZ", Pos.Z);
            double radius = ArenaRadius + Math.Max(0f, margin);

            double dx = player.Pos.X - cx;
            double dz = player.Pos.Z - cz;

            return dx * dx + dz * dz <= radius * radius;
        }

        public EntityPlayer GetNearestRitualParticipant()
        {
            IPlayer[] all = World.AllOnlinePlayers;
            if (all == null)
                return null;

            EntityPlayer best = null;
            double bestDistanceSq = double.MaxValue;

            foreach (IPlayer player in all)
            {
                if (!IsRitualParticipant(player))
                    continue;

                EntityPlayer pe = player.Entity;
                if (pe == null || !pe.Alive)
                    continue;

                EnumGameMode mode =
                    player.WorldData?.CurrentGameMode ?? EnumGameMode.Survival;

                if (mode == EnumGameMode.Spectator ||
                    (!AllowCreativeParticipants && mode == EnumGameMode.Creative))
                {
                    continue;
                }

                if (!IsInsideRitualArena(pe, 0.75f))
                    continue;

                double dx = pe.Pos.X - Pos.X;
                double dz = pe.Pos.Z - Pos.Z;
                double distanceSq = dx * dx + dz * dz;

                if (distanceSq >= bestDistanceSq)
                    continue;

                bestDistanceSq = distanceSq;
                best = pe;
            }

            return best;
        }

        public ItemStack[] GetHarvestableDrops(
            IWorldAccessor world,
            BlockPos pos,
            IPlayer byPlayer)
        {
            if (world.Side != EnumAppSide.Server)
            {
                return Array.Empty<ItemStack>();
            }

            HashSet<string> lootPlayers =
                GetQualifiedLootPlayers();

            int lootPlayerCount = lootPlayers.Count;
            if (lootPlayerCount <= 0)
            {
                return Array.Empty<ItemStack>();
            }

            List<ItemStack> drops = new List<ItemStack>();

            string trueKillerUid =
                WatchedAttributes.GetString(TrueKillerAttribute, null);

            bool hasTrueKiller =
                !string.IsNullOrEmpty(trueKillerUid) &&
                lootPlayers.Contains(trueKillerUid);

            int spiritBasePerPlayer = IsGaiaII ? 10 : 6;
            int trueKillerBonus = IsGaiaII ? 6 : 2;

            int gaiaSpirits =
                spiritBasePerPlayer * lootPlayerCount +
                (hasTrueKiller ? trueKillerBonus : 0);

            AddLoot(
                drops,
                world,
                "botaniastory:gaiaspirit",
                gaiaSpirits
            );

            if (!IsGaiaII)
            {
                return drops.ToArray();
            }

            // По одной Кости судьбы за каждого игрока, заслужившего лут
            AddLoot(
                drops,
                world,
                "botaniastory:gaialootdice",
                lootPlayerCount
            );

            int manasteelTotal =
                world.Rand.NextDouble() < 0.90
                    ? world.Rand.Next(8, 16) * lootPlayerCount
                    : 0;

            int manaGearTotal =
                world.Rand.NextDouble() < 0.70
                    ? world.Rand.Next(8, 14) * lootPlayerCount
                    : 0;

            int manaQuartzTotal =
                world.Rand.NextDouble() < 0.50
                    ? world.Rand.Next(4, 7) * lootPlayerCount
                    : 0;

            AddLoot(
                drops,
                world,
                "game:ingot-manasteel",
                manasteelTotal
            );

            AddLoot(
                drops,
                world,
                "botaniastory:manaitem-managear",
                manaGearTotal
            );

            AddLoot(
                drops,
                world,
                "botaniastory:manaitem-manaquartz",
                manaQuartzTotal
            );

            Dictionary<string, int> runeTotals =
                new Dictionary<string, int>(StringComparer.Ordinal);

            int runeRolls = world.Rand.Next(1, 7);

            for (int roll = 0; roll < runeRolls; roll++)
            {
                if (world.Rand.NextDouble() >= 0.30)
                    continue;

                string runeType =
                    GaiaRuneTypes[world.Rand.Next(GaiaRuneTypes.Length)];

                int runeCount =
                    world.Rand.Next(2, 5) * lootPlayerCount;

                if (runeTotals.TryGetValue(runeType, out int current))
                {
                    runeTotals[runeType] = current + runeCount;
                }
                else
                {
                    runeTotals[runeType] = runeCount;
                }
            }

            foreach (string runeType in GaiaRuneTypes)
            {
                if (!runeTotals.TryGetValue(runeType, out int quantity))
                    continue;

                AddLoot(
                    drops,
                    world,
                    "botaniastory:rune-" + runeType,
                    quantity
                );
            }

            int overgrowthSeedBase;
            double seedRoll = world.Rand.NextDouble();

            if (seedRoll < 0.40)
            {
                overgrowthSeedBase = 3;
            }
            else if (seedRoll < 0.75)
            {
                overgrowthSeedBase = 4;
            }
            else if (seedRoll < 0.92)
            {
                overgrowthSeedBase = 5;
            }
            else
            {
                overgrowthSeedBase = 6;
            }

            AddLoot(
                drops,
                world,
                "botaniastory:overgrowthseed",
                overgrowthSeedBase * lootPlayerCount
            );

            return drops.ToArray();
        }

        private HashSet<string> GetQualifiedLootPlayers()
        {
            HashSet<string> result =
                new HashSet<string>(StringComparer.Ordinal);

            EnsureRitualParticipantCache();

            ITreeAttribute damageTree =
                Attributes.GetTreeAttribute(PlayerDamageAttribute);

            if (damageTree == null || ritualParticipantUids.Count == 0)
                return result;

            int participantCount =
                Math.Max(
                    1,
                    WatchedAttributes.GetInt(
                        "gaiaPlayerCount",
                        ritualParticipantUids.Count
                    )
                );

            ITreeAttribute health =
                WatchedAttributes.GetTreeAttribute("health");

            float maxHealth =
                health?.GetFloat("maxhealth", 0f) ?? 0f;

            if (maxHealth <= 0f)
                return result;

            // Требуется 30% от доли здоровья на одного участника
            float requiredDamage =
                maxHealth / participantCount *
                LootContributionRequiredShare;

            foreach (string uid in ritualParticipantUids)
            {
                if (damageTree.GetFloat(uid, 0f) + 0.001f < requiredDamage)
                    continue;

                result.Add(uid);
            }

            return result;
        }

        private void RecordPlayerDamage(
            EntityPlayer attacker,
            float actualDamage,
            bool killingBlow)
        {
            if (attacker == null ||
                actualDamage <= 0f ||
                string.IsNullOrEmpty(attacker.PlayerUID))
            {
                return;
            }

            IPlayer player = attacker.Player;
            if (player == null || !IsRitualParticipant(player))
                return;

            ITreeAttribute damageTree =
                Attributes.GetOrAddTreeAttribute(PlayerDamageAttribute);

            damageTree.SetFloat(
                attacker.PlayerUID,
                damageTree.GetFloat(attacker.PlayerUID, 0f) + actualDamage
            );

            if (killingBlow)
            {
                WatchedAttributes.SetString(
                    TrueKillerAttribute,
                    attacker.PlayerUID
                );
            }
        }

        // Разбиваем лут на стаки, чтобы не превысить MaxStackSize
        private static void AddLoot(List<ItemStack> drops, IWorldAccessor world, string code, int quantity)
        {
            if (quantity <= 0) return;

            Item item = world.GetItem(new AssetLocation(code));

            if (item == null)
            {
                world.Logger.Warning("[BotaniaStory] Gaia loot item not found: {0}", code);
                return;
            }

            int maxStackSize = Math.Max(1, item.MaxStackSize);

            while (quantity > 0)
            {
                int stackSize = Math.Min(quantity, maxStackSize);
                drops.Add(new ItemStack(item, stackSize));
                quantity -= stackSize;
            }
        }

        public bool CanReceivePixieDamage(EntityPlayer owner)
        {
            if (owner == null) return false;

            return GetPixieDamageBudget(owner) > 0.001f;
        }

        private float GetPixieDamageBudget(EntityPlayer owner)
        {
            return WatchedAttributes.GetFloat(
                PixieDamageBudgetPrefix + owner.EntityId,
                0f
            );
        }

        private void AddPixieDamageBudget(
            EntityPlayer owner,
            float damage)
        {
            if (owner == null || damage <= 0f) return;

            string key =
                PixieDamageBudgetPrefix + owner.EntityId;

            WatchedAttributes.SetFloat(
                key,
                WatchedAttributes.GetFloat(key, 0f) + damage
            );
        }

        private void SpendPixieDamageBudget(
            EntityPlayer owner,
            float damage)
        {
            if (owner == null || damage <= 0f) return;

            string key =
                PixieDamageBudgetPrefix + owner.EntityId;

            float left =
                Math.Max(
                    0f,
                    WatchedAttributes.GetFloat(key, 0f) - damage
                );

            WatchedAttributes.SetFloat(key, left);
        }

        private float GetCurrentHealth()
        {
            ITreeAttribute health =
                WatchedAttributes.GetTreeAttribute("health");

            return health?.GetFloat("currenthealth", 0f) ?? 0f;
        }

        public override bool ReceiveDamage(DamageSource damageSource, float damage)
        {
            bool damagingHit =
                World.Side == EnumAppSide.Server &&
                damageSource != null &&
                damageSource.Type != EnumDamageType.Heal &&
                damage > 0f;

            EntityPlayer causingPlayer =
                damagingHit
                    ? ResolveDamageCause(damageSource) as EntityPlayer
                    : null;

            if (damagingHit &&
                causingPlayer != null &&
                IsDamageBlockedByArenaBarrier(causingPlayer))
            {
                return false;
            }

            bool pixieHit =
                damagingHit &&
                damageSource.SourceEntity is EntityElementiumPixie &&
                causingPlayer != null;

            bool directPlayerHit =
                damagingHit &&
                !pixieHit &&
                causingPlayer != null;

            if (damagingHit)
            {
                // Урон блокируется во время недоступных фаз
                if (WatchedAttributes.GetFloat("gaiaBirthTimer", 0f) > 0f) return false;
                if (WatchedAttributes.GetBool("isLevitating", false)) return false;

                if (pixieHit)
                {
                    float budget =
                        GetPixieDamageBudget(causingPlayer);

                    if (budget <= 0.001f) return false;

                    damage = Math.Min(damage, budget);
                }

                if (MaxDamagePerHit > 0f && damage > MaxDamagePerHit)
                {
                    damage = MaxDamagePerHit;
                }
            }

            float healthBefore =
                damagingHit
                    ? GetCurrentHealth()
                    : 0f;

            bool received = base.ReceiveDamage(damageSource, damage);

            if (received && damagingHit)
            {
                float actualDamage =
                    Math.Max(
                        0f,
                        healthBefore - GetCurrentHealth()
                    );

                if (directPlayerHit)
                {
                    AddPixieDamageBudget(
                        causingPlayer,
                        actualDamage
                    );
                }
                else if (pixieHit)
                {
                    SpendPixieDamageBudget(
                        causingPlayer,
                        actualDamage
                    );
                }

                RecordPlayerDamage(
                    causingPlayer,
                    actualDamage,
                    !Alive
                );

                if (Alive)
                {
                    NotifyTeleportTaskAboutDamage(damageSource);
                }
            }

            return received;
        }

        private void NotifyTeleportTaskAboutDamage(DamageSource damageSource)
        {
            if (gaiaTeleportTask != null)
            {
                gaiaTeleportTask.NotifyDamaged(damageSource);
                return;
            }

            var tasks = GetBehavior<EntityBehaviorTaskAI>()?.TaskManager?.AllTasks;
            if (tasks == null) return;

            foreach (var task in tasks)
            {
                if (task is AiTaskGaiaTeleport teleportTask)
                {
                    gaiaTeleportTask = teleportTask;
                    gaiaTeleportTask.NotifyDamaged(damageSource);
                    return;
                }
            }
        }

        private static Entity ResolveDamageCause(DamageSource damageSource)
        {
            if (damageSource?.CauseEntity != null)
            {
                return damageSource.CauseEntity;
            }

            if (damageSource?.SourceEntity is IProjectile projectile &&
                projectile.FiredBy != null)
            {
                return projectile.FiredBy;
            }

            return damageSource?.GetCauseEntity();
        }

        private bool IsDamageBlockedByArenaBarrier(EntityPlayer causingPlayer)
        {
            if (causingPlayer == null) return false;
            if (causingPlayer.Pos.Dimension != Pos.Dimension) return true;

            Vec3d sourcePoint = GetEntityCenter(causingPlayer);
            Vec3d targetPoint = GetEntityCenter(this);

            // Урон блокируется между разными сторонами барьера
            return GetArenaBarrierSide(sourcePoint) !=
                   GetArenaBarrierSide(targetPoint);
        }

        private void RemoveProjectilesCrossingBarrier()
        {
            Vec3d center = new Vec3d(
                WatchedAttributes.GetDouble("gaiaSpawnPosX", Pos.X),
                Pos.Y,
                WatchedAttributes.GetDouble("gaiaSpawnPosZ", Pos.Z)
            );

            Entity[] projectiles = World.GetEntitiesAround(
                center,
                ArenaRadius + 4f,
                40f,
                e => e.Alive && e is IProjectile
            );

            if (projectiles == null) return;

            foreach (Entity projectileEntity in projectiles)
            {
                if (!(projectileEntity is IProjectile projectile)) continue;
                if (projectile.Stuck) continue;
                if (!(projectile.FiredBy is EntityPlayer shooter)) continue;

                if (shooter.Pos.Dimension != Pos.Dimension)
                {
                    projectileEntity.Die(EnumDespawnReason.Removed);
                    continue;
                }

                Vec3d shooterPoint = GetEntityCenter(shooter);
                Vec3d projectilePoint = GetEntityCenter(projectileEntity);

                if (GetArenaBarrierSide(shooterPoint) ==
                    GetArenaBarrierSide(projectilePoint))
                {
                    continue;
                }

                // Снаряд удаляется после пересечения барьера
                projectileEntity.Die(EnumDespawnReason.Removed);
            }
        }

        private int GetArenaBarrierSide(Vec3d point)
        {
            double cx = WatchedAttributes.GetDouble("gaiaSpawnPosX", Pos.X);
            double cz = WatchedAttributes.GetDouble("gaiaSpawnPosZ", Pos.Z);

            double dx = point.X - cx;
            double dz = point.Z - cz;
            double radiusSq = ArenaRadius * ArenaRadius;

            return dx * dx + dz * dz <= radiusSq ? -1 : 1;
        }

        private static Vec3d GetEntityCenter(Entity entity)
        {
            double centerOffsetY = 0.5;

            if (entity?.OriginCollisionBox != null)
            {
                centerOffsetY =
                    (entity.OriginCollisionBox.Y1 + entity.OriginCollisionBox.Y2) * 0.5;
            }

            return new Vec3d(
                entity.Pos.X,
                entity.Pos.Y + centerOffsetY,
                entity.Pos.Z
            );
        }

        // Масштабирование

        private void ApplyHealthScaling()
        {
            if (WatchedAttributes.GetBool("gaiaHpScaled", false)) return;

            int playerCount =
                Math.Max(
                    1,
                    WatchedAttributes.GetInt("gaiaPlayerCount", 1)
                );

            float mul =
                (IsGaiaII ? GaiaIIHealthMultiplier : 1f) *
                playerCount;

            ITreeAttribute ht = WatchedAttributes.GetTreeAttribute("health");
            if (ht == null) return;

            float baseMax = ht.GetFloat("basemaxhealth", ht.GetFloat("maxhealth", 10f));
            float scaled = baseMax * mul;

            ht.SetFloat("basemaxhealth", scaled);
            ht.SetFloat("maxhealth", scaled);
            ht.SetFloat("currenthealth", scaled);
            WatchedAttributes.SetBool("gaiaHpScaled", true);
            WatchedAttributes.MarkPathDirty("health");
        }

        private void ApplyDamageScaling()
        {
            float mul =
                IsGaiaII
                    ? GaiaIIDamageMultiplier
                    : 1f;

            if (mul <= 1f)
                return;

            try
            {
                var taskAi = GetBehavior<EntityBehaviorTaskAI>();
                var tasks = taskAi?.TaskManager?.AllTasks;
                if (tasks == null) return;

                foreach (var task in tasks)
                {
                    FieldInfo fi = FindFloatField(task.GetType(), "damage");
                    if (fi == null) continue;

                    float baseDmg = (float)fi.GetValue(task);
                    fi.SetValue(task, baseDmg * mul);
                }
            }
            catch (Exception e)
            {
                World.Logger.Warning("[BotaniaStory] Gaia damage scaling failed: {0}", e);
            }
        }

        private static FieldInfo FindFloatField(Type t, string name)
        {
            while (t != null)
            {
                FieldInfo fi = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                if (fi != null && fi.FieldType == typeof(float)) return fi;
                t = t.BaseType;
            }
            return null;
        }


        // Основной тик

        public override void OnGameTick(float dt)
        {
            base.OnGameTick(dt);

            if (World.Side == EnumAppSide.Server)
            {
                Pos.Motion.X = 0;
                Pos.Motion.Z = 0;
                Controls.Forward = false;
                Controls.Backward = false;
                Controls.Left = false;
                Controls.Right = false;

                // Жёсткая граница
                ConstrainToArena();

                try
                {
                    playerConfineScanTimer += dt;
                    if (playerConfineScanTimer >= PlayerConfineScanInterval)
                    {
                        playerConfineScanTimer = 0f;
                        ConfinePlayersBackstop();
                    }

                    minionConfineScanTimer += dt;
                    if (minionConfineScanTimer >= MinionConfineScanInterval)
                    {
                        minionConfineScanTimer = 0f;
                        ConfineMinions();
                    }

                    ritualCheckTimer += dt;
                    if (ritualCheckTimer >= RitualCheckInterval)
                    {
                        float elapsed = ritualCheckTimer;
                        ritualCheckTimer = 0f;
                        CheckRitualEnd(elapsed);
                    }

                    projectileBarrierScanTimer += dt;
                    if (projectileBarrierScanTimer >= ProjectileBarrierScanInterval)
                    {
                        projectileBarrierScanTimer = 0f;
                        RemoveProjectilesCrossingBarrier();
                    }
                }
                catch (Exception e)
                {
                    if (!confineErrorLogged)
                    {
                        confineErrorLogged = true;
                        World.Logger.Warning("[BotaniaStory] Gaia confinement failed, disabled for this fight: {0}", e);
                    }
                }

                if (!Alive) return;


                // ФАЗА РОЖДЕНИЯ

                float birthTimer =
                    WatchedAttributes.GetFloat(
                        "gaiaBirthTimer",
                        0f
                    );

                if (birthTimer > 0f)
                {
                    // Во время рождения Гайа не падает, даже если арена уже уничтожена
                    Controls.IsFlying = true;

                    Pos.Motion.X = 0;
                    Pos.Motion.Y = 0;
                    Pos.Motion.Z = 0;

                    SuppressActiveAiTasks();

                    WatchedAttributes.SetFloat(
                        "gaiaBirthTimer",
                        Math.Max(0f, birthTimer - dt)
                    );

                    return;
                }



                // Страховка разрушенной арены
                // Выполняется ТОЛЬКО после завершения рождения
                // Весь поиск поверхности находится в AiTaskGaiaTeleport


                bool emergencyFloating = false;

                try
                {
                    emergencyFloating =
                        EnsureArenaSupport();
                }
                catch (Exception e)
                {
                    if (!arenaSupportErrorLogged)
                    {
                        arenaSupportErrorLogged = true;

                        World.Logger.Warning(
                            "[BotaniaStory] Gaia arena support check failed: {0}",
                            e
                        );
                    }

                    // При ошибке не позволяем Гайе упасть
                    Controls.IsFlying = true;

                    Pos.Motion.X = 0;
                    Pos.Motion.Y = 0;
                    Pos.Motion.Z = 0;

                    emergencyFloating = true;
                }



                // Проверка режимма ярости
                UpdateRageMode(dt);



                // ФАЗА ЛЕВИТАЦИИ


                if (WatchedAttributes.GetBool("isLevitating", false))
                {
                    Pos.Motion.Y = 0;
                    Controls.IsFlying = true; // ОТКЛЮЧАЕМ ГРАВИТАЦИЮ ДВИЖКА

                    // ТАЙМЕР БЕЗОПАСНОСТИ 1: Ждем пока все мобы заспавнятся
                    float graceTimer = WatchedAttributes.GetFloat("levitationGraceTimer", 0f);
                    if (graceTimer > 0)
                    {
                        WatchedAttributes.SetFloat("levitationGraceTimer", graceTimer - dt);
                        return; // Прерываем выполнение, ждем
                    }

                    // ТАЙМЕР БЕЗОПАСНОСТИ 2: Защита от софтлока (вечного зависания)
                    float maxTimer = WatchedAttributes.GetFloat("maxLevitationTimer", 60f);
                    if (maxTimer > 0)
                    {
                        WatchedAttributes.SetFloat("maxLevitationTimer", maxTimer - dt);
                    }
                    else
                    {
                        // Если время истекло, принудительно спускаем босса
                        WatchedAttributes.SetBool("isLevitating", false);
                        Controls.IsFlying = false;
                        return;
                    }

                    // Проверка прислужников раз в секунду
                    minionScanTimer += dt;
                    if (minionScanTimer > 1.0f)
                    {
                        minionScanTimer = 0f;

                        Entity[] minions = World.GetEntitiesAround(Pos.XYZ, 40f, 40f,
                            e => e.Alive && e.WatchedAttributes.GetLong("spawnedByGaia", 0) == this.EntityId);

                        // Если прислужников не осталось - Гайа падает вниз до истечения таймера
                        if (minions == null || minions.Length == 0)
                        {
                            WatchedAttributes.SetBool("isLevitating", false);
                            Controls.IsFlying = false; // ВКЛЮЧАЕМ ГРАВИТАЦИЮ ОБРАТНО
                        }
                    }

                    return; // Гайа заморожена в воздухе
                }
                else
                {
                    if (emergencyFloating)
                    {
                        Controls.IsFlying = true;
                        Pos.Motion.Y = 0;
                    }
                    else
                    {
                        Controls.IsFlying = false;
                    }
                }

                EntityPlayer nearestPlayer = GetNearestRitualParticipant();
                if (nearestPlayer != null)
                {
                    double dx = nearestPlayer.Pos.X - Pos.X;
                    double dz = nearestPlayer.Pos.Z - Pos.Z;
                    float targetYaw = (float)Math.Atan2(dx, dz);
                    Pos.Yaw = targetYaw;
                }
            }
            else if (World.Side == EnumAppSide.Client)
            {
                UpdateBossMusic();
            }
        }

        // В фазе рождения глушим все активные AI-таски каждый тик: таск стартует внутри base.OnGameTick и тут же останавливается, не успевая нанести урон.
        private void SuppressActiveAiTasks()
        {
            try
            {
                var tm = GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
                var active = tm?.ActiveTasksBySlot;
                if (active == null) return;

                for (int i = 0; i < active.Length; i++)
                {
                    var task = active[i];
                    if (task != null) tm.StopTask(task.GetType());
                }
            }
            catch (Exception e)
            {
                if (!aiSuppressErrorLogged)
                {
                    aiSuppressErrorLogged = true;
                    World.Logger.Warning("[BotaniaStory] Gaia birth AI suppression failed: {0}", e);
                }
            }
        }

        // Горизонтальный барьер: если Гайа дальше ArenaRadius от центра спавна, подтягиваем ровно на границу круга
        private void ConstrainToArena()
        {
            double spawnX = WatchedAttributes.GetDouble("gaiaSpawnPosX", Pos.X);
            double spawnZ = WatchedAttributes.GetDouble("gaiaSpawnPosZ", Pos.Z);

            double dx = Pos.X - spawnX;
            double dz = Pos.Z - spawnZ;
            double distSq = dx * dx + dz * dz;

            if (distSq > ArenaRadius * ArenaRadius)
            {
                double dist = Math.Sqrt(distSq);
                double k = ArenaRadius / dist;

                Pos.X = spawnX + dx * k;
                Pos.Z = spawnZ + dz * k;
                Pos.Motion.X = 0;
                Pos.Motion.Z = 0;
            }
        }

        // Редкий серверный бэкстоп: работает только в полосе, умерших/респавнутых далеко не меняется
        private void ConfinePlayersBackstop()
        {
            double cx = WatchedAttributes.GetDouble("gaiaSpawnPosX", Pos.X);
            double cy = WatchedAttributes.GetDouble("gaiaSpawnPosY", Pos.Y);
            double cz = WatchedAttributes.GetDouble("gaiaSpawnPosZ", Pos.Z);

            IPlayer[] players = World.GetPlayersAround(new Vec3d(cx, cy, cz), ArenaRadius + PlayerConfineMargin + 2f, 30f);
            if (players == null) return;

            double triggerDist = ArenaRadius + PlayerHardClampBuffer;
            double outerDist = ArenaRadius + PlayerConfineMargin;

            foreach (IPlayer plr in players)
            {
                EntityPlayer pe = plr.Entity;
                if (pe == null || !pe.Alive) continue;
                if (!IsRitualParticipant(plr)) continue;

                EnumGameMode mode = plr.WorldData?.CurrentGameMode ?? EnumGameMode.Survival;
                if (mode == EnumGameMode.Spectator ||
                    (!AllowCreativeParticipants && mode == EnumGameMode.Creative)) continue;

                double dx = pe.Pos.X - cx;
                double dz = pe.Pos.Z - cz;
                double distSq = dx * dx + dz * dz;

                if (distSq <= triggerDist * triggerDist) continue;
                if (distSq > outerDist * outerDist) continue;

                double dist = Math.Sqrt(distSq);
                double k = (ArenaRadius - PlayerClampReturnDepth) / dist;

                pe.TeleportToDouble(cx + dx * k, pe.Pos.Y, cz + dz * k);
            }
        }

        // Мобы, заспавненные Гайей, не могут покинуть арену
        private void ConfineMinions()
        {
            double cx = WatchedAttributes.GetDouble("gaiaSpawnPosX", Pos.X);
            double cy = WatchedAttributes.GetDouble("gaiaSpawnPosY", Pos.Y);
            double cz = WatchedAttributes.GetDouble("gaiaSpawnPosZ", Pos.Z);

            Entity[] minions = World.GetEntitiesAround(new Vec3d(cx, cy, cz), ArenaRadius + 8f, 40f,
                e => e.Alive && e.EntityId != this.EntityId
                     && e.WatchedAttributes.GetLong("spawnedByGaia", 0) == this.EntityId);
            if (minions == null) return;

            double rSq = ArenaRadius * ArenaRadius;
            foreach (Entity m in minions)
            {
                double dx = m.Pos.X - cx;
                double dz = m.Pos.Z - cz;
                double distSq = dx * dx + dz * dz;
                if (distSq <= rSq) continue;

                double dist = Math.Sqrt(distSq);
                double k = ArenaRadius / dist;
                double nx = cx + dx * k;
                double nz = cz + dz * k;

                m.Pos.X = nx;
                m.Pos.Z = nz;
                m.Pos.Motion.X = 0;
                m.Pos.Motion.Z = 0;
            }
        }

        // Ритуал сброшен, если в арене нет ни одного живого игрока дольше RitualAbandonSeconds
        // Обходим AllOnlinePlayers (надежнее GetPlayersAround). В 1.22 Pos - единственная актуальная позиция
        private void CheckRitualEnd(float dt)
        {
            bool anyAlive = false;
            IPlayer[] all = World.AllOnlinePlayers;

            if (all != null)
            {
                foreach (IPlayer player in all)
                {
                    if (!IsRitualParticipant(player))
                        continue;

                    EntityPlayer pe = player.Entity;
                    if (pe == null || !pe.Alive)
                        continue;

                    EnumGameMode mode =
                        player.WorldData?.CurrentGameMode ?? EnumGameMode.Survival;

                    if (mode == EnumGameMode.Spectator ||
                        (!AllowCreativeParticipants && mode == EnumGameMode.Creative))
                    {
                        continue;
                    }

                    if (IsInsideRitualArena(pe, PlayerHardClampBuffer + 0.5f))
                    {
                        anyAlive = true;
                        break;
                    }
                }
            }

            if (anyAlive)
            {
                noPlayerTimer = 0f;
                return;
            }

            noPlayerTimer += dt;
            if (noPlayerTimer >= RitualAbandonSeconds)
            {
                EndRitual();
            }
        }

        // Сброс: убираем прислужников и саму Гайю без лута (это не смерть, а откат боя)
        private void EndRitual()
        {
            Entity[] minions = World.GetEntitiesAround(Pos.XYZ, ArenaRadius + 10f, 40f,
                e => e.Alive && e.EntityId != this.EntityId
                     && e.WatchedAttributes.GetLong("spawnedByGaia", 0) == this.EntityId);
            if (minions != null)
            {
                foreach (Entity m in minions) m.Die(EnumDespawnReason.Removed);
            }

            this.Die(EnumDespawnReason.Removed);
        }
        private bool EnsureArenaSupport()
        {
            // Специальная фаза левитации сама управляет положением и гравитацией Гайи
            if (WatchedAttributes.GetBool(
                "isLevitating",
                false))
            {
                return false;
            }


            // Всё нормально: под Гайей есть поверхность практически прямо под ногами
            if (AiTaskGaiaTeleport.HasImmediateArenaSupport(this))
            {
                WatchedAttributes.SetBool(
                    "gaiaEmergencyFloating",
                    false
                );

                return false;
            }



            // опоры нет Сразу блокируем падение ещё до поиска

            Pos.Motion.Y = 0;
            Controls.IsFlying = true;



            // Просим систему телепорта найти ближайшую поверхность на уровне арены

            if (AiTaskGaiaTeleport.TryEmergencyTeleportToNearestSupport(
                this,
                out Vec3d safePos))
            {
                Pos.SetPos(
                    safePos.X,
                    safePos.Y,
                    safePos.Z
                );

                Pos.Motion.X = 0;
                Pos.Motion.Y = 0;
                Pos.Motion.Z = 0;

                Controls.IsFlying = false;

                WatchedAttributes.SetBool(
                    "gaiaEmergencyFloating",
                    false
                );

                return false;
            }



            // Вообще ни одного подходящего блока на арене нет - просто зависаем.


            Pos.Motion.X = 0;
            Pos.Motion.Y = 0;
            Pos.Motion.Z = 0;

            Controls.IsFlying = true;

            WatchedAttributes.SetBool(
                "gaiaEmergencyFloating",
                true
            );

            // На арене буквально некуда телепортироваться
            WatchedAttributes.SetBool(
                "gaiaTeleportBlocked",
                true
            );

            return true;
        }
        private void UpdateRageMode(float dt)
        {
            if (WatchedAttributes.GetFloat(
                "gaiaBirthTimer",
                0f) > 0f)
            {
                return;
            }


            rageArenaScanTimer += dt;

            if (rageArenaScanTimer <
                RageArenaScanInterval)
            {
                return;
            }

            rageArenaScanTimer = 0f;


            try
            {
                bool wasRaging =
                    WatchedAttributes.GetBool(
                        "gaiaRageMode",
                        false
                    );



                // идеальная площать арен
                int idealColumns = cachedIdealArenaColumns;
                if (idealColumns <= 0)
                {
                    idealColumns =
                        AiTaskGaiaTeleport.CountIdealArenaColumns(this);
                    cachedIdealArenaColumns = idealColumns;
                }

                if (idealColumns <= 0)
                    return;



                // Сколько колонн опоры осталось
                int supportColumns =
                    AiTaskGaiaTeleport.CountArenaSupportColumns(
                        this
                    );



                // Процент разрушенности арены 
                float intactPercent =
                    (float)supportColumns /
                    idealColumns;

                float destroyedPercent =
                    1f - intactPercent;


                // На всякий случай ограничиваем 0..1
                destroyedPercent =
                    Math.Max(
                        0f,
                        Math.Min(
                            1f,
                            destroyedPercent
                        )
                    );



                bool shouldRage;

                if (wasRaging)
                {

                    shouldRage =
                        destroyedPercent >=
                        RageExitDestroyedPercent;
                }
                else
                {

                    shouldRage =
                        destroyedPercent >=
                        RageEnterDestroyedPercent;
                }


                if (shouldRage == wasRaging)
                    return;


                WatchedAttributes.SetBool(
                    "gaiaRageMode",
                    shouldRage
                );



                // Вход в режим ярости
                if (shouldRage)
                {
                    World.PlaySoundAt(
                        new AssetLocation(
                            "botaniastory",
                            "sounds/gaia_scream"
                        ),
                        Pos.X,
                        Pos.Y,
                        Pos.Z
                    );


                }
                else
                {
                }
            }
            catch (Exception)
            {
                if (!rageScanErrorLogged)
                {
                    rageScanErrorLogged = true;


                }
            }
        }
        private void InitializeRageModeOnSpawn()
        {
            try
            {
                int idealColumns = cachedIdealArenaColumns;
                if (idealColumns <= 0)
                {
                    idealColumns =
                        AiTaskGaiaTeleport.CountIdealArenaColumns(this);
                    cachedIdealArenaColumns = idealColumns;
                }

                if (idealColumns <= 0)
                    return;


                int supportColumns =
                    AiTaskGaiaTeleport.CountArenaSupportColumns(
                        this
                    );


                float intactPercent =
                    (float)supportColumns /
                    idealColumns;

                float destroyedPercent =
                    1f - intactPercent;


                destroyedPercent =
                    Math.Max(
                        0f,
                        Math.Min(
                            1f,
                            destroyedPercent
                        )
                    );


                bool shouldRage =
                    destroyedPercent >=
                    RageEnterDestroyedPercent;


                WatchedAttributes.SetBool(
                    "gaiaRageMode",
                    shouldRage
                );


                if (shouldRage)
                {
                    World.PlaySoundAt(
                        new AssetLocation(
                            "botaniastory",
                            "sounds/gaia_scream"
                        ),
                        Pos.X,
                        Pos.Y,
                        Pos.Z
                    );
                }
            }
            catch (Exception)
            {
                if (!rageScanErrorLogged)
                {
                    rageScanErrorLogged = true;
                }
            }
        }
    }
}