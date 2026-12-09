using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class FileOperations : Node
{
    public enum FileType { Folder, Image, Audio, Model, Mesh, Gdscript, Gdshader, Environment, Material3D, Video, Scene }

    public static Texture2D file_colored_texture() => GD.Load<Texture2D>("uid://mwmlqweqemfk");
    public static Texture2D folder_colored_texture() => GD.Load<Texture2D>("uid://h5xgw3ns54ys");
    public static Texture2D speaker_texture() => GD.Load<Texture2D>("uid://dcqki3r6v5dxo");
    public static Texture2D cube_texture() => GD.Load<Texture2D>("uid://bw47linn7yref");
    public static Texture2D shader_texture() => GD.Load<Texture2D>("res://resources/Images/ActorIcons/Shader.svg");
    public static int scene_file_type() => (int)FileType.Scene;
    public static int video_file_type() => (int)FileType.Video;

    internal static readonly Settings ExtensionTable = new()
    {
        [(int)FileType.Video] = new GArray { "mp4", "mov", "mkv", "webm", "avi", "m4v", "ogv", "mpeg", "mpg", "wmv", "ts" },
        [(int)FileType.Image] = new GArray { "png","jpg","jpeg","webp","bmp","svg","tga","hdr","exr" },
        [(int)FileType.Audio] = new GArray { "mp3","wav","ogg","flac" },
        [(int)FileType.Model] = new GArray { "fbx","glb","gltf" },
        [(int)FileType.Gdscript] = new GArray { "gd" },
        [(int)FileType.Gdshader] = new GArray { "gdshader" },
        [(int)FileType.Environment] = new GArray { "tres" },
        [(int)FileType.Material3D] = new GArray { "tres" },
        [(int)FileType.Mesh] = new GArray { "tres" },
    };

    public static bool is_path_inside(string parent_path, string child_path)
    {
        using var operations = new FileOperationsNative();
        return operations.is_path_inside(parent_path, child_path);
    }

    public static bool file_is_sensitive(string file_path)
    {
        using var operations = new FileOperationsNative();
        return operations.file_is_sensitive(file_path);
    }

    public static bool path_exists(string path)
    {
        using var operations = new FileOperationsNative();
        return operations.path_exists(path);
    }

    public static string get_lowest_directory(string path)
    {
        using var operations = new FileOperationsNative();
        return operations.get_lowest_directory(path);
    }

    public static void _update_local_project_filesystem_if_file_in_project(string file)
    {
        using var operations = new FileOperationsNative();
        operations.update_project(file);
    }

    public static GArray file_type_to_extension(int file_type)
    {
        using var operations = new FileOperationsNative();
        return operations.file_type_to_extension(file_type);
    }

    public static string _get_tres_type(string path)
    {
        using var operations = new FileOperationsNative();
        return operations.get_tres_type(path);
    }

    public static int get_type_of_file(string file_path)
    {
        using var operations = new FileOperationsNative();
        return operations.get_type_of_file(file_path);
    }

    public static void delete_directory(string directory)
    {
        using var operations = new FileOperationsNative();
        operations.delete_directory(directory);
    }

    public static void create_folder_at(string path)
    {
        using var operations = new FileOperationsNative();
        operations.create_folder_at(path);
    }

    public static void delete_file(string file_path)
    {
        using var operations = new FileOperationsNative();
        operations.delete_file(file_path);
    }

    public static void move_to_trash(string dir)
    {
        using var operations = new FileOperationsNative();
        operations.move_to_trash(dir);
    }

    public static void move_to_project_trash(string dir)
    {
        using var operations = new FileOperationsNative();
        operations.move_to_project_trash(dir);
    }

    public static void flush_project_trash()
    {
        using var operations = new FileOperationsNative();
        operations.flush_project_trash();
    }

    public static void open_file(string file)
    {
        using var operations = new FileOperationsNative();
        operations.open_file(file);
    }

    public static void move_absolute(string from_path, string to_dir)
    {
        using var operations = new FileOperationsNative();
        operations.move_absolute(from_path, to_dir);
    }

    public static void move_files(string path_to_move_to, Godot.Collections.Array<string> files_to_move)
    {
        using var operations = new FileOperationsNative();
        operations.move_files(path_to_move_to, files_to_move);
    }

    public static string get_changed_name_path(string path, string new_name)
    {
        using var operations = new FileOperationsNative();
        return operations.get_changed_name_path(path, new_name);
    }

    public static string get_unique_name(string path)
    {
        using var operations = new FileOperationsNative();
        return operations.get_unique_name(path);
    }

    public static void rename_absolute(string path, string new_name)
    {
        using var operations = new FileOperationsNative();
        operations.rename_absolute(path, new_name);
    }

    public static void duplicate_path_absolute(string from_path, string to_path)
    {
        using var operations = new FileOperationsNative();
        operations.duplicate_path_absolute(from_path, to_path);
    }

    public static void duplicate_directory(string from_path, string to_path)
    {
        using var operations = new FileOperationsNative();
        operations.duplicate_directory(from_path, to_path);
    }

    public static void duplicate_file(string from_path, string to_path)
    {
        using var operations = new FileOperationsNative();
        operations.duplicate_file(from_path, to_path);
    }

    public static void save_resource(Resource res)
    {
        using var operations = new FileOperationsNative();
        operations.save_resource(res);
    }

    public static bool dir_path_string_is_valid(string path)
    {
        using var operations = new FileOperationsNative();
        return operations.dir_path_string_is_valid(path);
    }

    public static Texture2D? load_image(string path)
    {
        using var operations = new FileOperationsNative();
        return operations.load_image(path);
    }


    public static Variant get_file_dialog_path(FileDialog dialog) => GodotAsyncResult.StartVariant(WaitForFileDialog(dialog));

    private static async Task<Variant> WaitForFileDialog(FileDialog dialog)
    {
        using var operations = new FileOperationsNative();
        using var state = operations.begin_dialog(dialog);
        var tree = dialog.GetTree();
        while (!state.finished && IsInstanceValid(dialog) && dialog.IsInsideTree())
            await dialog.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        return state.result;
    }

    public static Variant get_file_thumbnail(string file) =>
        GodotAsyncResult.StartVariant(Thumbnail(file));

    private static async Task<Variant> Thumbnail(string path)
    {
        if (Engine.GetMainLoop() is not SceneTree tree)
            return default;
        return Variant.From(await ProjectFileThumbnailRequest.Load(tree.Root, path));
    }

    public static AudioStream? load_audio(string path) => ActorAudio.source(path);

    public static PackedScene? load_3d_model(string path)
    {
        using var operations = new FileModelImportOperations();
        return operations.load_3d_model(path);
    }
}
