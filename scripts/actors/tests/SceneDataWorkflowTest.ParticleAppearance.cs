using Godot;
using System.Threading.Tasks;

public partial class SceneDataWorkflowTest
{
    private async Task VerifySurfaceFadePixels(StandardMaterial3D particle)
    {
        if (DisplayServer.GetName() == "headless") return;
        var viewport = new SubViewport { Size = new Vector2I(88, 88), OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        viewport.AddChild(new Camera3D { Current = true });
        var wallMaterial = new StandardMaterial3D { AlbedoColor = Colors.Blue, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
        var wall = new MeshInstance3D { Position = new Vector3(0, 0, -2.04f),
            Mesh = new QuadMesh { Size = Vector2.One * 3, Material = wallMaterial } };
        viewport.AddChild(wall);
        var material = (StandardMaterial3D)particle.Duplicate();
        material.AlbedoTexture = null;
        material.AlbedoColor = Colors.Red;
        material.BlendMode = BaseMaterial3D.BlendModeEnum.Mix;
        material.BillboardMode = BaseMaterial3D.BillboardModeEnum.Disabled;
        material.VertexColorUseAsAlbedo = false;
        var quad = new MeshInstance3D { Position = new Vector3(0, 0, -2),
            Mesh = new QuadMesh { Size = Vector2.One, Material = material } };
        viewport.AddChild(quad);
        async Task<Color> Center()
        {
            for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = viewport.GetTexture().GetImage();
            return image.GetPixel(44, 44);
        }
        try
        {
            material.ProximityFadeEnabled = false;
            var hard = await Center();
            material.ProximityFadeEnabled = true;
            material.ProximityFadeDistance = .3f;
            var softened = await Center();
            wall.Position = new Vector3(0, 0, -2.8f);
            var separated = await Center();
            Check(hard.R > .8f && softened.R < hard.R - .1f && softened.B > hard.B + .2f && separated.R > .8f,
                $"Surface fade blends the particle appearance near opaque geometry and clears the fade when separated ({hard}, {softened}, {separated})");
        }
        finally { viewport.QueueFree(); }
    }
}
