using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace BotaniaStory.entities
{
    public class EntityBabylonPortal : Entity, IRenderer
    {
        private const EnumRenderStage PortalRenderStage = EnumRenderStage.Opaque;
        private float missingParentTime;
        private ICoreClientAPI capi;
        private MeshRef quadMesh;
        private int textureId;
        private bool rendererRegistered;
        private readonly Matrixf modelMat = new Matrixf();

        public override bool ApplyGravity => false;
        public override bool IsInteractable => false;
        public override byte[] LightHsv { get; set; } = new byte[] { 3, 7, 16 };

        public double RenderOrder => 0.45;
        public int RenderRange => 128;

        public long ParentProjectileId
        {
            get => WatchedAttributes.GetLong("parentProjectileId", 0);
            set => WatchedAttributes.SetLong("parentProjectileId", value);
        }

        public override void Initialize(EntityProperties properties, ICoreAPI api, long inChunkIndex3d)
        {
            base.Initialize(properties, api, inChunkIndex3d);

            if (api is not ICoreClientAPI clientApi)
                return;

            capi = clientApi;

            MeshData quad = QuadMeshUtil.GetQuad();
            quad.Rgba = new byte[4 * 4];
            for (int i = 0; i < quad.Rgba.Length; i++) quad.Rgba[i] = 255;
            quadMesh = capi.Render.UploadMesh(quad);

            textureId = capi.Render.GetOrLoadTexture(new AssetLocation("botaniastory", "textures/entity/babylon.png"));
            capi.Event.RegisterRenderer(this, PortalRenderStage, "botaniastory-babylonportal");
            rendererRegistered = true;
        }

        public override void OnGameTick(float dt)
        {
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
                    DespawnPortal();
                }
                else if (missingParentTime > 1f)
                {
                    Die(EnumDespawnReason.Expire);
                }

                return;
            }

            missingParentTime = 0f;

            if (!weapon.IsCharging)
            {
                if (World.Side == EnumAppSide.Server)
                {
                    DespawnPortal();
                }
                return;
            }

            Pos.SetPos(
                weapon.Pos.X,
                weapon.Pos.Y,
                weapon.Pos.Z
            );

            // Портал направляется вдоль оружия
            Pos.Yaw = weapon.Pos.Yaw + GameMath.PIHALF;
            Pos.Pitch = 0;
            Pos.Motion.Set(0, 0, 0);

            if (World.Side == EnumAppSide.Client)
            {
                Pos.Roll = (float)((World.ElapsedMilliseconds * 0.0035) % GameMath.TWOPI);
            }
        }

        public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
        {
            if (stage != PortalRenderStage || capi == null || quadMesh == null || textureId == 0 || !Alive)
                return;

            EntityPlayer player = capi.World.Player?.Entity;
            if (player == null)
                return;

            float size = Properties?.Client?.Size ?? 3.2f;
            float scale = size * 0.5f;

            modelMat
                .Identity()
                .Translate(
                    (float)(Pos.X - player.CameraPos.X),
                    (float)(Pos.InternalY - player.CameraPos.Y),
                    (float)(Pos.Z - player.CameraPos.Z)
                )
                .RotateY(GameMath.PIHALF + Pos.Yaw)
                .RotateZ(Pos.Roll)
                .Scale(scale, scale, scale);

            IRenderAPI render = capi.Render;
            IStandardShaderProgram shader = render.PreparedStandardShader(
                (int)Pos.X,
                (int)Pos.InternalY,
                (int)Pos.Z
            );

            shader.Tex2D = textureId;
            shader.ModelMatrix = modelMat.Values;
            shader.ViewMatrix = render.CameraMatrixOriginf;
            shader.ProjectionMatrix = render.CurrentProjectionMatrix;
            shader.RgbaTint = ColorUtil.WhiteArgbVec;
            shader.AlphaTest = 0.001f;
            shader.NormalShaded = 0;
            shader.ExtraGlow = 255;
            shader.DontWarpVertices = 1;

            render.GLEnableDepthTest();
            render.GLDepthMask(false);
            render.GlToggleBlend(true, EnumBlendMode.Standard);
            render.GlDisableCullFace();

            try
            {
                render.RenderMesh(quadMesh);
            }
            finally
            {
                render.GlEnableCullFace();
                render.GlToggleBlend(false);
                render.GLDepthMask(true);
                shader.Stop();
            }
        }

        public override void OnEntityDespawn(EntityDespawnData despawn)
        {
            DisposeRenderer();
            base.OnEntityDespawn(despawn);
        }

        public void Dispose()
        {
            DisposeRenderer();
        }

        private void DisposeRenderer()
        {
            if (capi != null && rendererRegistered)
            {
                capi.Event.UnregisterRenderer(this, PortalRenderStage);
                rendererRegistered = false;
            }

            quadMesh?.Dispose();
            quadMesh = null;
        }

        private void DespawnPortal()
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
