using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class ModuleLinkOperations
{
    private static Resource Document(RefCounted session)=>session.Get("document").As<Resource>();
    private static string[] Roots(Resource document)=>Components(document).Where(c=>Get(Values(c),"module_linked",false).AsBool()).Select(c=>Text(c,"id")).ToArray();
    public string refresh(RefCounted session,string id,bool reset)
        => UpdateSource(session, id, reset, null, "", "");

    internal string Relink(RefCounted session, string id, string expected, string replacement, string host)
        => UpdateSource(session, id, false, replacement, expected, host);

    private string UpdateSource(RefCounted session, string id, bool reset, string? replacement, string expected, string host)
    {
        using var gesture = session.Get("_gesture").AsGodotDictionary();
        if (gesture.Count > 0) return "Finish the current edit before updating linked sources.";
        var document = Document(session);
        var group = _documents.component(document, id);
        if (group == null) return "Select a linked model instance.";
        using var values = Values(group);
        string current = Get(values, "architecture_module_source", "").AsString();
        bool relink = replacement != null;
        if (relink && (current != expected || !Get(values, "module_linked", false).AsBool()))
            return "The original model link changed while the picker was open.";
        var ancestors = host.Length == 0 ? Array.Empty<string>() : new[] { Files()._path(host) };
        using var cache = new Settings();
        using var loaded = load(replacement ?? current, ancestors, cache);
        var source = loaded["document"].As<Resource>();
        if (source == null) return loaded["error"].AsString();
        if (relink)
        {
            var available = Components(source).Select(item => Text(item, "id")).ToHashSet(StringComparer.Ordinal);
            foreach (var part in Components(document))
            {
                using var bindings = Bindings(part);
                if (!bindings.TryGetValue(id, out var baseline)) continue;
                using var details = baseline.AsGodotDictionary();
                if (!available.Contains(Get(details, "source", "").AsString()))
                    return "Choose a copy of the original model. The replacement is missing components used by this instance.";
            }
        }

        var candidate = document.Call("snapshot").As<Resource>();
        string error = replace(candidate, id, source, reset);
        if (error.Length == 0 && relink && _documents.component(candidate, id) is { } candidateGroup)
        {
            using var candidateValues = Values(candidateGroup);
            candidateValues["architecture_module_source"] = replacement!;
        }
        if (error.Length == 0)
        {
            var errors = candidate.Call("validate").AsStringArray();
            if (errors.Length > 0) error = "The source update is incompatible with local rig or hierarchy edits: " + errors[0];
        }
        if (error.Length > 0)
        {
            candidate.Dispose();
            return error;
        }
        session.Call("begin");
        session.Set("document", candidate);
        session.Call("commit", relink ? "Relink model instance" : reset ? "Reset linked source overrides" : "Update linked model instance");
        return "";
    }
    public Settings resolve(Resource document)
    {
        var roots=Roots(document);if(roots.Length==0)return new Settings {["document"]=document,["error"]="",["dependencies"]=new GArray()};var candidate=document.Call("snapshot").As<Resource>();var cache=new Settings();foreach(string id in roots){var group=_documents.component(candidate,id);if(group==null)continue;var source=load(Get(Values(group),"architecture_module_source", "").AsString(),Array.Empty<string>(),cache);var loaded=source["document"].As<Resource>();if(loaded==null)return Failure(source["error"].AsString());string error=replace(candidate,id,loaded,false);if(error.Length>0)return Failure(error);}var errors=candidate.Call("validate").AsStringArray();return new Settings {["document"]=errors.Length==0?Variant.From(candidate):default,["error"]=errors.Length>0?errors[0]:"",["dependencies"]=new GArray(cache.Keys)};
    }
    public string refresh_changed(RefCounted session,string path)
    {
        var document=Document(session);bool affected=false;foreach(var item in Components(document))if(Get(Values(item),"module_linked",false).AsBool()&&depends_on(Get(Values(item),"architecture_module_source", "").AsString(),path)){affected=true;break;}if(!affected)return "";var resolved=resolve(document);var candidate=resolved["document"].As<Resource>();if(candidate==null)return resolved["error"].AsString();var errors=candidate.Call("validate").AsStringArray();if(errors.Length>0)return errors[0];if(session.Get("_gesture").AsGodotDictionary().Count>0)return "Finish the current edit before updating linked sources.";session.Call("begin");session.Set("document",candidate);session.Call("commit","Update linked model sources");return "";
    }
    public void make_unique(RefCounted session,string id)
    {
        var document=Document(session);var group=_documents.component(document,id);if(group==null)return;session.Call("begin");var values=Values(group);values.Remove("architecture_module_source");values.Remove("module_linked");foreach(var item in Components(document))if(Get(Values(item),"_module_bindings").VariantType==Variant.Type.Dictionary)Bindings(item).Remove(id);session.Call("commit","Make model instance unique");
    }
}
