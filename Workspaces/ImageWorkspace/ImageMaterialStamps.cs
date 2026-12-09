using Godot;

[GlobalClass]
public partial class ImageMaterialStamps : RefCounted
{
    public KiwiTextureMaterial? value { get; set; }
    public Image? coordinates { get; set; }
    public ImageTexture? texture { get; set; }
    public Vector2I coordinate_size { get; set; }
    public Vector2I source_size { get; set; }
    public Rect2I bounds { get; set; }
    public double distance { get; set; }
    public bool started { get; set; }
    public double direction { get; set; }
    public Image? tail_backup { get; set; }
    public Rect2I tail_area { get; set; }

    private readonly ImageMaterialStampOperations _operations = new();

    public void begin(KiwiImageCanvas canvas, KiwiTextureMaterial material) => _operations.begin(this, canvas, material);
    public double interval(KiwiImageCanvas canvas) => _operations.interval(this, canvas);
    public double radius_factor() => _operations.radius_factor(this);
    public void paint_line(KiwiImageCanvas canvas, Vector2 from, Vector2 to, bool upload) => _operations.paint_line(this, canvas, from, to, upload);
    public void dab(KiwiImageCanvas canvas, Vector2 point) => _operations.dab(this, canvas, point);
    public Rect2I map_area(Rect2I source) => _operations.map_area(this, source);
    public void restore_tail() => _operations.restore_tail(this);
    public void capture_tail(Rect2I area) => _operations.capture_tail(this, area);
    public void upload(KiwiLivePaintRegion region) => _operations.upload(this, region);
    public void commit(KiwiLivePaintRegion region) => _operations.commit(this, region);
}
