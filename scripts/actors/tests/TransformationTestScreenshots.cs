using Godot;

internal static class TransformationTestScreenshots
{
    internal static Error Save(Image image,string filename)
    {
        if(image==null||image.IsEmpty())return Error.InvalidData;
        string folder=ProjectSettings.GlobalizePath("res://.godot/verification");
        if(!DirAccess.DirExistsAbsolute(folder))
        {
            var created=DirAccess.MakeDirRecursiveAbsolute(folder);
            if(created!=Error.Ok&&!DirAccess.DirExistsAbsolute(folder))return created;
        }
        return image.SavePng(folder.PathJoin(filename));
    }
}
