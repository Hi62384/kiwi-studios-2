using Godot;
using System;

internal sealed class CompositeSpriteBake : IDisposable
{
    internal sealed record Options(double Start, double End, double Rate, Vector2I Size, int Columns, int Rows, int Padding,
        Rect2I Crop, Vector2 Pivot, KiwiSpriteSheet.Playback Playback, bool ColumnMajor, bool Transparent);

    internal KiwiSpriteSheet Sheet { get; }
    private readonly Image _atlas;
    private readonly Options _options;

    internal CompositeSpriteBake(Options options, Vector2I sourceSize, double duration)
    {
        _options = options;
        if (!double.IsFinite(options.Start) || !double.IsFinite(options.End) || !double.IsFinite(options.Rate) ||
            options.Start < 0 || options.End <= options.Start || options.End > duration + .000001 || options.Rate is < 1 or > 240)
            throw new ArgumentException("Choose a valid frame range and frame rate.");
        double frameCount = Math.Max(1, Math.Ceiling((options.End - options.Start) * options.Rate - 1e-8));
        int columns = options.Columns;
        if (columns is < 1 or > 512 || options.Rows is < 0 or > 512 || frameCount > 512 * 512)
            throw new ArgumentException("The sprite sheet needs a smaller frame range or grid.");
        int frames = (int)frameCount;
        int rows = options.Rows == 0 ? (frames + columns - 1) / columns : options.Rows;
        if (rows > 512 || rows * columns < frames || options.Padding is < 0 or > 256 ||
            options.Size.X is < 1 or > 8192 || options.Size.Y is < 1 or > 8192 || !options.Pivot.IsFinite())
            throw new ArgumentException("The sprite grid, frame size or padding cannot fit the requested frames.");
        var source = new Rect2I(Vector2I.Zero, sourceSize);
        var crop = options.Crop.HasArea() ? source.Intersection(options.Crop) : source;
        if (!crop.HasArea()) throw new ArgumentException("The crop must overlap the source canvas.");
        long width = (long)columns * (options.Size.X + options.Padding) + options.Padding;
        long height = (long)rows * (options.Size.Y + options.Padding) + options.Padding;
        if (width > 8192 || height > 8192 || width * height * 4 > 256L * 1024 * 1024)
            throw new ArgumentException("The sprite sheet exceeds the 8192-pixel axis or 256 MiB texture limit.");
        Sheet = new KiwiSpriteSheet
        {
            FrameCount = frames, FramesPerSecond = options.Rate, Grid = new Vector2I(columns, rows), FrameSize = options.Size,
            Padding = options.Padding, SourceStart = options.Start, SourceRegion = crop, Pivot = options.Pivot,
            PlaybackMode = options.Playback, ColumnMajor = options.ColumnMajor
        };
        _atlas = Image.CreateEmpty((int)width, (int)height, false, Image.Format.Rgba8);
        if (!options.Transparent) _atlas.Fill(Colors.Black);
    }

    internal void Add(CompositeBuffer buffer, CompositeWorkspacePreview preview, int index)
    {
        using var display = preview.display_preview(buffer.image!);
        using var tile = display.GetRegion(Sheet.SourceRegion);
        if (tile.GetSize() != Sheet.FrameSize)
            tile.Resize(Sheet.FrameSize.X, Sheet.FrameSize.Y, Image.Interpolation.Lanczos);
        var source = new Rect2I(Vector2I.Zero, tile.GetSize());
        Vector2I destination = Sheet.Region(index).Position;
        if (_options.Transparent) _atlas.BlitRect(tile, source, destination);
        else _atlas.BlendRect(tile, source, destination);
    }

    internal Error Save(string path)
    {
        Sheet.Atlas = ImageTexture.CreateFromImage(_atlas);
        string destination = ProjectSettings.GlobalizePath(path);
        string extension = System.IO.Path.GetExtension(destination);
        if (extension != ".res" && extension != ".tres") return Error.FileUnrecognized;
        string staging = destination + "." + Guid.NewGuid().ToString("N") + extension;
        try
        {
            Error saved = ResourceSaver.Save(Sheet, staging, ResourceSaver.SaverFlags.Compress);
            if (saved == Error.Ok) System.IO.File.Move(staging, destination, true);
            return saved;
        }
        finally { System.IO.File.Delete(staging); }
    }

    public void Dispose()
    {
        Sheet.Dispose();
        _atlas.Dispose();
    }
}
