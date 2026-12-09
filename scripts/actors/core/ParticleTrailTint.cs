using Godot;
using System;

internal sealed class ParticleTrailTint : IDisposable
{
    private Texture2D? _source;
    private byte[]? _pixels;
    private Vector2I _sourceSize;
    private (Color Head, Color Tail, float Repeat)? _last;
    private ImageTexture? _texture;
    private Vector2I _textureSize;
    private byte[] _buffer = Array.Empty<byte>();
    private bool _sourceDirty = true;

    private void SourceChanged()
    {
        var previous = _last;
        _sourceDirty = true;
        if (previous is { } settings) Update(_source, settings.Head, settings.Tail, settings.Repeat);
    }

    public void Dispose()
    {
        if (_source != null && GodotObject.IsInstanceValid(_source)) _source.Changed -= SourceChanged;
        _source = null;
        _pixels = null;
        _last = null;
    }

    internal Texture2D? Update(Texture2D? source, Color head, Color tail, float repeat)
    {
        head = Clean(head);
        tail = Clean(tail);
        repeat = float.IsFinite(repeat) ? Math.Clamp(repeat, .01f, 64f) : 1;
        if (source == null) repeat = 1;
        var settings = (head, tail, repeat);
        if (source != _source)
        {
            if (_source != null && GodotObject.IsInstanceValid(_source)) _source.Changed -= SourceChanged;
            _source = source;
            if (_source != null) _source.Changed += SourceChanged;
            _sourceDirty = true;
        }
        if (_sourceDirty)
        {
            _sourceDirty = false;
            _pixels = null;
            _last = null;
            _sourceSize = Vector2I.Zero;
            using var image = source?.GetImage();
            if (image != null && !image.IsEmpty() && (!image.IsCompressed() || image.Decompress() == Error.Ok))
            {
                if (image.HasMipmaps()) image.ClearMipmaps();
                image.Resize(Math.Min(128, image.GetWidth()), Math.Min(256, image.GetHeight()), Image.Interpolation.Bilinear);
                image.Convert(Image.Format.Rgba8);
                _sourceSize = image.GetSize();
                _pixels = image.GetData();
            }
        }
        if (_last == settings) return _texture;
        int width = _pixels == null ? 1 : _sourceSize.X;
        int height = _pixels == null ? 128 : Math.Clamp((int)Math.Ceiling(_sourceSize.Y * repeat), 128, 1024);
        var size = new Vector2I(width, height);
        if (_buffer.Length != width * height * 4) _buffer = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            float position = y / (float)(height - 1);
            var tint = head.Lerp(tail, position);
            float tile = position * repeat;
            float textureRow = (tile - MathF.Floor(tile)) * _sourceSize.Y - .5f;
            int y0 = (int)MathF.Floor(textureRow);
            float blend = textureRow - y0;
            int low = _pixels == null ? 0 : ((y0 % _sourceSize.Y) + _sourceSize.Y) % _sourceSize.Y;
            int high = _pixels == null ? 0 : (low + 1) % _sourceSize.Y;
            for (int x = 0; x < width; x++)
            {
                int at = (y * width + x) * 4;
                int a = (low * width + x) * 4, b = (high * width + x) * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    float sample = _pixels == null ? 255 : Mathf.Lerp(_pixels[a + channel], _pixels[b + channel], blend);
                    _buffer[at + channel] = (byte)Math.Clamp(Mathf.RoundToInt(sample * tint[channel]), 0, 255);
                }
            }
        }
        using var result = Image.CreateFromData(width, height, false, Image.Format.Rgba8, _buffer);
        if (_texture != null)
        {
            if (size == _textureSize) _texture.Update(result);
            else _texture.SetImage(result);
            _textureSize = size;
        }
        else
        {
            _texture = ImageTexture.CreateFromImage(result);
            _textureSize = size;
        }
        _last = settings;
        return _texture;
    }

    private static Color Clean(Color color)
    {
        for (int channel = 0; channel < 4; channel++)
            color[channel] = float.IsFinite(color[channel]) ? Math.Clamp(color[channel], 0, 1) : 1;
        return color;
    }
}
