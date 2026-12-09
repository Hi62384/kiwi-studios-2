using Godot;
using System;
public partial class UiActorOperations
{
    public void visual_ready(Node2D visual){var texture=ActorUIVisual.SharedSolidTexture;if(texture==null){using var white=Image.CreateEmpty(1,1,false,Image.Format.Rgba8);white.Fill(Colors.White);texture=ImageTexture.CreateFromImage(white);ActorUIVisual.SharedSolidTexture=texture;}visual.Set("solid_texture",texture);}
    public void visual_draw(Node2D visual)
    {
        var dimensions = visual.Get("dimensions").AsVector2();
        var texture = visual.Get("texture").As<Texture2D>();
        if (texture != null)
        {
            float ratio = Math.Min(dimensions.X / texture.GetWidth(), dimensions.Y / texture.GetHeight());
            Vector2 fit = texture.GetSize() * ratio;
            Vector2 pivot = visual is ActorUIVisual ui ? ui.TexturePivot : Vector2.One / 2;
            visual.DrawTextureRect(texture, new Rect2(-fit * pivot, fit), false);
            return;
        }
        int shape = visual.Get("shape").AsInt32();
        if (shape < 0) return;
        Color fill = visual.Get("fill").AsColor();
        float width = visual.Get("width").AsSingle();
        if (shape == 5)
        {
            visual.DrawLine(new Vector2(-dimensions.X / 2, 0), new Vector2(dimensions.X / 2, 0), fill, Math.Max(width, 1), true);
            return;
        }
        Vector2[] polygon = ShapePolygon(shape, dimensions);
        var uvs = new Vector2[polygon.Length];
        for (int index = 0; index < polygon.Length; index++) uvs[index] = (polygon[index] + dimensions / 2) / dimensions;
        visual.DrawColoredPolygon(polygon, fill, uvs, visual.Get("solid_texture").As<Texture2D>());
        if (width <= 0) return;
        var border = new Vector2[polygon.Length + 1];
        polygon.CopyTo(border, 0);
        border[^1] = border[0];
        visual.DrawPolyline(border, visual.Get("outline").AsColor(), width, true);
    }

    internal static Vector2[] ShapePolygon(int shape, Vector2 size)
    {
        Vector2 half = size / 2;
        if (shape == 2) return new[] { new Vector2(0, -half.Y), half, new Vector2(-half.X, half.Y) };
        if (shape == 3) return new[] { new Vector2(0, -half.Y), new Vector2(half.X, 0), new Vector2(0, half.Y), new Vector2(-half.X, 0) };
        if (shape is not (1 or 4)) return new[] { -half, new Vector2(half.X, -half.Y), half, new Vector2(-half.X, half.Y) };
        bool star = shape == 4;
        var points = new Vector2[star ? 10 : 64];
        for (int index = 0; index < points.Length; index++)
        {
            float angle = index * Mathf.Tau / points.Length - (star ? Mathf.Pi / 2 : 0);
            float radius = star && index % 2 != 0 ? .45f : 1;
            points[index] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * half * radius;
        }
        return points;
    }
}
