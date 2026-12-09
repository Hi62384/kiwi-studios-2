using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;

public partial class ModelSessionEdits
{
    private static Godot.Collections.Array<string> Roots(Dictionary<string,Resource> lookup,IEnumerable<string> ids)
    {var chosen=ids.ToArray();return new Godot.Collections.Array<string>(chosen.Where(id=>!chosen.Any(other=>ModelDocumentOperations.Descendant(lookup,id,other))));}
    private static void FilterComponents(Resource document,Func<Resource,bool> keep)
    {var source=document.Get("components").AsGodotArray();var filtered=source.Duplicate(false);filtered.Clear();foreach(Variant value in source)if(keep(value.As<Resource>()))filtered.Add(value);document.Set("components",filtered);}
    internal bool DuplicateSelectedFaces(RefCounted owner, bool preview)
    {
        if (owner is KiwiModelSession currentSession) currentSession.last_edit_error = "";
        if (owner.Get("_gesture").AsGodotDictionary().Count > 0)
        {
            if (owner is KiwiModelSession busySession)
                busySession.last_edit_error = "Finish or cancel the current edit before duplicating faces.";
            return false;
        }
        var item = Primary(owner);
        if (item?.Get("mesh").As<Resource>() is not Resource mesh || item.Get("locked").AsBool())
            return false;
        if (owner is KiwiModelSession model && item is KiwiModelComponent component && !model.document.editable_component(component))
        {
            model.last_edit_error = "Show and unlock the mesh and its parents before editing.";
            return false;
        }
        if (item is KiwiModelComponent { binding: { rigid_bone_id.Length: 0 } } && owner is KiwiModelSession session)
        {
            var originalDocument = session.document;
            session.begin();
            if (session.document != originalDocument || session.primary() != item)
            {
                session.cancel();
                session.last_edit_error = "The selection changed; duplicate the faces again.";
                return false;
            }
            string error = edit_mesh(session, "Duplicate faces", 0, preview);
            session.last_edit_error = error;
            if (error.Length > 0) session.cancel();
            return error.Length == 0;
        }
        if (item is KiwiModelComponent { binding: { rigid_bone_id.Length: > 0 } } rigid && owner is KiwiModelSession rigidSession)
        {
            if (!rigidSession.document.editable_component(rigid) || HasActiveModifiers(rigid))
            {
                rigidSession.last_edit_error = "Show and unlock the mesh and apply its modifiers before editing.";
                return false;
            }
            var document = rigidSession.document;
            rigidSession.begin();
            if (rigidSession.document != document || rigidSession.primary() != rigid)
            {
                rigidSession.cancel();
                rigidSession.last_edit_error = "The selection changed; duplicate the faces again.";
                return false;
            }
            var original = rigidSession._gesture.GetValueOrDefault("document", default).As<Resource>();
            string error;
            if (original == null) error = "The original mesh is unavailable.";
            else if (rigid.geometry_source != null)
                error = CompleteRigidGeneratedEdit(rigidSession, original, rigidSession.elements, 0, "Face", "Duplicate faces");
            else
            {
                using var duplicate = _geometry.DuplicateFaces(mesh, rigidSession.elements);
                if (duplicate.Count == 0) error = "Select faces to duplicate.";
                else
                {
                    rigid.mesh = duplicate["mesh"].As<KiwiModelMesh>();
                    rigid.generator = "";
                    rigidSession.elements = duplicate["selection"].AsInt32Array();
                    error = complete_rigid_topology_edit(rigidSession);
                }
            }
            rigidSession.last_edit_error = error;
            if (error.Length > 0) { rigidSession.cancel(); return false; }
            if (preview) Changed(rigidSession); else rigidSession.commit("Duplicate rigid faces");
            return true;
        }
        if (item.Get("skin_mesh").As<Mesh>() != null || item.Get("binding").As<Resource>() != null)
            return false;
        if (item is KiwiModelComponent { geometry_source: not null } && owner is KiwiModelSession importedSession)
        {
            var document = importedSession.document;
            importedSession.begin();
            if (importedSession.document != document || importedSession.primary() != item)
            {
                importedSession.cancel();
                importedSession.last_edit_error = "The selection changed; duplicate the faces again.";
                return false;
            }
            var original = importedSession._gesture.GetValueOrDefault("document", default).As<Resource>();
            string error = original == null ? "The original mesh is unavailable." :
                CompleteUnboundImportedEdit(importedSession, original, importedSession.elements, 0, "Face", "Duplicate faces");
            importedSession.last_edit_error = error;
            if (error.Length > 0) { importedSession.cancel(); return false; }
            if (preview) Changed(importedSession); else importedSession.commit("Duplicate imported faces");
            return true;
        }
        var nativeOriginalDocument = Doc(owner);
        owner.Call("begin");
        if (Doc(owner) != nativeOriginalDocument || Primary(owner) != item)
        {
            owner.Call("cancel");
            if (owner is KiwiModelSession changedSession) changedSession.last_edit_error = "The selection changed; duplicate the faces again.";
            return false;
        }
        using var output = _geometry.DuplicateFaces(mesh, owner.Get("elements").AsInt32Array());
        if (output.Count == 0) { owner.Call("cancel"); return false; }
        item.Set("mesh", output["mesh"]);
        item.Set("generator", "");
        owner.Set("elements", output["selection"]);
        if (preview) Changed(owner); else owner.Call("commit", "Duplicate faces");
        return true;
    }
    public void duplicate_selected(RefCounted owner,bool preview)
    {
        if(!preview)owner.Call("_invoke_pending_source_cancel");
        void Duplicate()
        {
            var document=Doc(owner);var lookup=ModelDocumentOperations.Lookup(document);var selected=Selected(owner);string[] roots=selected.ToArray();var mapping=new Godot.Collections.Dictionary();var copies=new List<Resource>();
            foreach(Variant value in document.Get("components").AsGodotArray())
            {var item=value.As<Resource>();string id=Text(item,"id");if(!selected.Contains(id)&&!roots.Any(root=>ModelDocumentOperations.Descendant(lookup,id,root)))continue;var copy=_components.copy_component(item,true);copy.Set("title",Text(copy,"title")+" copy");mapping[id]=copy.Get("id");copies.Add(copy);}
            var components=document.Get("components").AsGodotArray();foreach(var copy in copies){_remap.component(copy,mapping);if(mapping.TryGetValue(Text(copy,"parent_id"),out var parent))copy.Set("parent_id",parent);components.Add(copy);}
            selected.Clear();foreach(string id in roots)if(mapping.TryGetValue(id,out var mapped))selected.Add(mapped.AsString());
        }
        if(preview){owner.Call("begin");Duplicate();Changed(owner);}else Action(owner,"Duplicate components",Duplicate);
    }
    public string mirror_duplicate(RefCounted owner,int axis,double offset)
    {
        if((uint)axis>=3||!double.IsFinite(offset)||Math.Abs(offset)>1e9)return "Choose a finite mirror plane.";
        if(owner.Get("_gesture").AsGodotDictionary().Count>0&&!owner.Call("_pending_source_valid").AsBool())
            return "Finish the current modeling gesture before duplicating.";
        owner.Call("_invoke_pending_source_cancel");
        if(owner.Get("_gesture").AsGodotDictionary().Count>0)return "Finish the current modeling gesture before duplicating.";
        var document=Doc(owner);var lookup=ModelDocumentOperations.Lookup(document);
        var selected=Selected(owner);string[] chosen=selected.ToArray();
        if(chosen.Length==0)return "Select components to mirror.";
        if(chosen.Any(id=>!lookup.TryGetValue(id,out var item)||!ModelDocumentOperations.Accessible(lookup,item,true)))
            return "Unlock and show the selected components before duplicating.";
        var allItems=document.Get("components").AsGodotArray().Select(value=>value.As<Resource>()).ToArray();
        var copiedIds=new HashSet<string>(StringComparer.Ordinal);
        var pending=new Queue<string>();
        void IncludeTree(string root)
        {
            foreach(var item in allItems)
            {
                string id=Text(item,"id");
                if((id==root||ModelDocumentOperations.Descendant(lookup,id,root))&&copiedIds.Add(id))pending.Enqueue(id);
            }
        }
        foreach(string id in Roots(lookup,chosen))IncludeTree(id);
        while(pending.Count>0)
        {
            var item=lookup[pending.Dequeue()];
            string rigId=Text(item,"skeleton_id");
            bool hasSkin=item.Get("binding").As<Resource>()!=null||item.Get("skin_mesh").As<Mesh>()!=null||item.Get("skin").As<Skin>()!=null;
            if(hasSkin&&rigId.Length==0)return "A selected mesh has skin data but no associated skeleton.";
            if(rigId.Length>0)
            {
                if(!lookup.TryGetValue(rigId,out var rig)||!rig.Get("is_skeleton").AsBool())
                    return "A selected mesh refers to a missing skeleton.";
                if(!copiedIds.Contains(rigId))IncludeTree(rigId);
            }
            foreach(var modifier in item.Get("modifiers").AsGodotArray<Godot.Collections.Dictionary>())
            {
                if(!modifier.GetValueOrDefault("enabled",true).AsBool()||modifier.GetValueOrDefault("type","").AsString()!="Boolean")continue;
                string cutter=modifier.GetValueOrDefault("cutter_id","").AsString();
                if(cutter.Length==0)continue;
                if(!lookup.ContainsKey(cutter))return "A Boolean modifier refers to a missing cutter.";
                if(!copiedIds.Contains(cutter))IncludeTree(cutter);
            }
            if(ModelRetopologyFit.Active(item))
            {
                string reference=item.Get("parameters").AsGodotDictionary().GetValueOrDefault(ModelRetopologyFit.Reference,"").AsString();
                if(reference.Length>0)
                {
                    if(!lookup.ContainsKey(reference))return "A live retopology fit refers to a missing reference mesh.";
                    if(!copiedIds.Contains(reference))IncludeTree(reference);
                }
            }
        }
        var copiedSources=allItems.Where(item=>copiedIds.Contains(Text(item,"id"))).ToList();
        var roots=Roots(lookup,copiedIds);
        // Reflecting both world transforms leaves mesh-to-rig space unchanged:
        // (M * rig)^-1 * (M * mesh) == rig^-1 * mesh. The copied binding and
        // skin therefore stay valid, provided its armature is copied too.
        var mirrorScale=Vector3.One;mirrorScale[axis]=-1;
        var origin=Vector3.Zero;origin[axis]=(float)(offset*2);
        var mirror=new Transform3D(Basis.FromScale(mirrorScale),origin);
        var mirroredRoots=new Dictionary<string,Transform3D>(StringComparer.Ordinal);
        foreach(string id in roots)
        {
            var item=lookup[id];string parentId=Text(item,"parent_id");
            var parent=lookup.TryGetValue(parentId,out var parentItem)?ModelDocumentOperations.WorldTransform(lookup,parentItem):Transform3D.Identity;
            var world=ModelDocumentOperations.WorldTransform(lookup,item);
            if(!RigBindingGeometry.ValidTransform(parent)||!world.IsFinite())return "A parent or component transform cannot be mirrored safely.";
            var local=parent.AffineInverse()*mirror*world;
            if(!local.IsFinite())return "The mirrored transform is outside the supported range.";
            mirroredRoots[id]=local;
        }
        Action(owner,"Mirror duplicate components",()=>
        {
            var mapping=new Godot.Collections.Dictionary();var copies=new List<Resource>();
            foreach(var item in copiedSources)
            {
                string id=Text(item,"id");var copy=_components.copy_component(item,true);
                copy.Set("title",Text(copy,"title")+" mirrored");
                if(mirroredRoots.TryGetValue(id,out var transform))copy.Set("transform",transform);
                mapping[id]=copy.Get("id");copies.Add(copy);
            }
            var components=document.Get("components").AsGodotArray();
            foreach(var copy in copies)
            {
                _remap.component(copy,mapping);
                if(mapping.TryGetValue(Text(copy,"parent_id"),out var parent))copy.Set("parent_id",parent);
                components.Add(copy);
            }
            selected.Clear();foreach(string id in chosen)if(mapping.TryGetValue(id,out var mapped))selected.Add(mapped.AsString());
            owner.Set("mode","Object");ResetElements(owner);
        });
        return "";
    }
    public void group_selected(RefCounted owner)
    {
        owner.Call("_invoke_pending_source_cancel");
        owner.Set("last_edit_error", "");
        var current=ModelDocumentOperations.Lookup(Doc(owner));
        if(Selected(owner).Count==0)return;
        if(Selected(owner).Any(id=>!current.TryGetValue(id,out var item)||!ModelDocumentOperations.Accessible(current,item,true))){owner.Set("last_edit_error","Unlock and show selected components before grouping.");return;}
        if(Roots(current,Selected(owner)).Any(id=>!ModelDocumentOperations.WorldTransform(current,current[id]).IsFinite()))
        {owner.Set("last_edit_error","A selected component has an invalid transform and cannot be grouped safely.");return;}
        Action(owner,"Group components",()=>
        {
            var document=Doc(owner);var lookup=ModelDocumentOperations.Lookup(document);var group=EmptyComponent();string groupId=Guid.NewGuid().ToString("N");group.Set("id",groupId);group.Set("title","Group");group.Set("is_group",true);var roots=new List<Resource>();var worlds=new Dictionary<string,Transform3D>();Vector3 center=Vector3.Zero;
            foreach(string id in Roots(lookup,Selected(owner))){if(!lookup.TryGetValue(id,out var item))continue;roots.Add(item);var pose=ModelDocumentOperations.WorldTransform(lookup,item);worlds[id]=pose;center+=pose.Origin;}
            string parentId=roots.Count>0?Text(roots[0],"parent_id"):"";
            if(roots.Any(item=>Text(item,"parent_id")!=parentId))parentId="";
            var groupWorld=new Transform3D(Basis.Identity,center/Math.Max(1,roots.Count));
            var parentWorld=lookup.TryGetValue(parentId,out var parent)?ModelDocumentOperations.WorldTransform(lookup,parent):Transform3D.Identity;
            if(!RigBindingGeometry.ValidTransform(parentWorld)){parentId="";parentWorld=Transform3D.Identity;}
            group.Set("parent_id",parentId);group.Set("transform",parentWorld.AffineInverse()*groupWorld);document.Get("components").AsGodotArray().Add(group);
            foreach(var item in roots){item.Set("parent_id",groupId);item.Set("transform",groupWorld.AffineInverse()*worlds[Text(item,"id")]);}
            var selected=Selected(owner);selected.Clear();selected.Add(groupId);ResetElements(owner);
        });
    }
    public void ungroup_selected(RefCounted owner)
    {
        owner.Call("_invoke_pending_source_cancel");
        owner.Set("last_edit_error", "");
        var initial=ModelDocumentOperations.Lookup(Doc(owner));
        var selectedRoots=Roots(initial,Selected(owner));
        if(selectedRoots.Count==0||selectedRoots.Any(id=>!initial.TryGetValue(id,out var group)||!group.Get("is_group").AsBool()||
            !ModelDocumentOperations.Accessible(initial,group,true)))
        {owner.Set("last_edit_error","Select an unlocked group to ungroup it.");return;}

        var groupChildren=new Dictionary<string,List<Resource>>(StringComparer.Ordinal);
        var childWorlds=new Dictionary<string,Transform3D>(StringComparer.Ordinal);
        var parentInverses=new Dictionary<string,Transform3D>(StringComparer.Ordinal);
        foreach(string groupId in selectedRoots)
        {
            var group=initial[groupId];string parentId=Text(group,"parent_id");
            Transform3D parentWorld=initial.TryGetValue(parentId,out var parent)
                ?ModelDocumentOperations.WorldTransform(initial,parent):Transform3D.Identity;
            if(!RigBindingGeometry.ValidTransform(parentWorld))
            {owner.Set("last_edit_error","The group’s parent has a singular transform, so its children cannot be safely ungrouped.");return;}
            parentInverses[groupId]=parentWorld.AffineInverse();
            var children=initial.Values.Where(item=>Text(item,"parent_id")==groupId).ToList();
            if(children.Any(child=>!ModelDocumentOperations.Accessible(initial,child,true)))
            {owner.Set("last_edit_error","Unlock and show the group’s children before ungrouping.");return;}
            groupChildren[groupId]=children;
            foreach(var child in children)
            {
                Transform3D world=ModelDocumentOperations.WorldTransform(initial,child);
                if(!world.IsFinite()){owner.Set("last_edit_error","A child has an invalid world transform, so the group cannot be ungrouped safely.");return;}
                childWorlds[Text(child,"id")]=world;
            }
        }
        Action(owner,"Ungroup components",()=>
        {
            var document=Doc(owner);var lookup=ModelDocumentOperations.Lookup(document);var removed=selectedRoots.ToHashSet(StringComparer.Ordinal);
            var moved=new List<string>();
            foreach(string groupId in selectedRoots)
            {
                if(!lookup.TryGetValue(groupId,out var group))continue;
                string parentId=Text(group,"parent_id");
                Transform3D inverse=parentInverses[groupId];
                foreach(var child in groupChildren[groupId])
                {
                    string childId=Text(child,"id");
                    if(!lookup.TryGetValue(childId,out var current)||!childWorlds.TryGetValue(childId,out var world))continue;
                    current.Set("parent_id",parentId);current.Set("transform",inverse*world);moved.Add(childId);
                }
            }
            FilterComponents(document,item=>!removed.Contains(Text(item,"id")));
            var selected=Selected(owner);selected.Clear();foreach(string id in moved)selected.Add(id);ResetElements(owner);
        });
    }
    public void parent_selected(RefCounted owner,bool unparent)
    {
        owner.Call("_invoke_pending_source_cancel");
        var target=Primary(owner);if(target==null)return;var ids=new Godot.Collections.Array<string>(Selected(owner));if(!unparent)ids.Remove(Text(target,"id"));owner.Call("reparent_components",ids,unparent?"":Text(target,"id"));
    }
    public bool can_reparent(RefCounted owner,Godot.Collections.Array<string> ids,string parentId)
    {
        var lookup=ModelDocumentOperations.Lookup(Doc(owner));lookup.TryGetValue(parentId,out var target);if(parentId.Length>0&&(target==null||!ModelDocumentOperations.Accessible(lookup,target,true)||!RigBindingGeometry.ValidTransform(ModelDocumentOperations.WorldTransform(lookup,target))))return false;bool changes=false;var roots=Roots(lookup,ids);
        Transform3D inverse=target!=null?ModelDocumentOperations.WorldTransform(lookup,target).AffineInverse():Transform3D.Identity;
        if(!inverse.IsFinite())return false;
        foreach(string id in ids)
        {if(!lookup.TryGetValue(id,out var item)||!ModelDocumentOperations.Accessible(lookup,item,true)||id==parentId||ModelDocumentOperations.Descendant(lookup,parentId,id))return false;var world=ModelDocumentOperations.WorldTransform(lookup,item);if(!world.IsFinite()||(roots.Contains(id)&&!(inverse*world).IsFinite()))return false;if(roots.Contains(id))changes|=Text(item,"parent_id")!=parentId;}
        return changes;
    }
    public Godot.Collections.Array<string> _reparent_roots(RefCounted owner,Godot.Collections.Array<string> ids)=>Roots(ModelDocumentOperations.Lookup(Doc(owner)),ids);
    public void reparent_components(RefCounted owner,Godot.Collections.Array<string> ids,string parentId)
    {
        owner.Call("_invoke_pending_source_cancel");
        if(!owner.Call("can_reparent",ids,parentId).AsBool())return;var lookup=ModelDocumentOperations.Lookup(Doc(owner));var roots=Roots(lookup,ids);var worlds=new Dictionary<string,Transform3D>();foreach(string id in roots)worlds[id]=ModelDocumentOperations.WorldTransform(lookup,lookup[id]);
        Transform3D inverse=lookup.TryGetValue(parentId,out var target)?ModelDocumentOperations.WorldTransform(lookup,target).AffineInverse():Transform3D.Identity;
        Action(owner,parentId.Length==0?"Unparent components":"Parent components",()=>
        {var current=ModelDocumentOperations.Lookup(Doc(owner));foreach(string id in roots)if(current.TryGetValue(id,out var item)){item.Set("parent_id",parentId);item.Set("transform",inverse*worlds[id]);}owner.Set("mode","Object");ResetElements(owner);});
    }
    public bool can_reorder_components(RefCounted owner,Godot.Collections.Array<string> ids,string targetId)
    {
        var lookup=ModelDocumentOperations.Lookup(Doc(owner));
        if(!lookup.TryGetValue(targetId,out var target)||!ModelDocumentOperations.Accessible(lookup,target,true))return false;
        var roots=Roots(lookup,ids);
        if(roots.Count==0||roots.Contains(targetId))return false;
        string parent=Text(target,"parent_id");
        foreach(string id in roots)
            if(!lookup.TryGetValue(id,out var item)||!ModelDocumentOperations.Accessible(lookup,item,true)||Text(item,"parent_id")!=parent)
                return false;
        return true;
    }
    public void reorder_components(RefCounted owner,Godot.Collections.Array<string> ids,string targetId,bool before)
    {
        owner.Call("_invoke_pending_source_cancel");
        if(!can_reorder_components(owner,ids,targetId))return;
        Action(owner,before?"Move components before":"Move components after",()=>
        {
            var document=Doc(owner);var lookup=ModelDocumentOperations.Lookup(document);var roots=Roots(lookup,ids);
            if(roots.Count==0||!lookup.TryGetValue(targetId,out var target))return;
            string parent=Text(target,"parent_id");var components=document.Get("components").AsGodotArray();
            var ordered=components.Select(value=>value.As<Resource>()).ToList();
            var siblingSlots=Enumerable.Range(0,ordered.Count)
                .Where(index=>Text(ordered[index],"parent_id")==parent).ToArray();
            var siblings=siblingSlots.Select(index=>ordered[index]).ToList();
            var moving=siblings.Where(item=>roots.Contains(Text(item,"id"))).ToList();
            if(moving.Count==0)return;
            var remaining=siblings.Where(item=>!roots.Contains(Text(item,"id"))).ToList();
            int insertion=remaining.FindIndex(item=>Text(item,"id")==targetId);
            if(insertion<0)return;
            if(!before)insertion++;
            remaining.InsertRange(insertion,moving);
            for(int index=0;index<siblingSlots.Length;index++)ordered[siblingSlots[index]]=remaining[index];
            components.Clear();foreach(var item in ordered)components.Add(item);
        });
    }
    public string delete_selected(RefCounted owner)
    {
        owner.Call("_invoke_pending_source_cancel");
        if(owner.Get("mode").AsString()!="Object")return owner.Get("elements").AsInt32Array().Length>0?owner.Call("edit_mesh","Delete").AsString():"";var selected=Selected(owner);
        var initial=ModelDocumentOperations.Lookup(Doc(owner));
        var removing=new HashSet<string>(selected.Where(id=>initial.TryGetValue(id,out var item)&&ModelDocumentOperations.Accessible(initial,item,true)));
        if(removing.Count==0)return "No editable components selected.";
        foreach(var item in initial.Values)
        {
            string id=Text(item,"id");var growth=item.Get("growth").As<Resource>();if(growth!=null&&removing.Contains(Text(growth,"source_id"))&&!removing.Contains(id))return "Delete or convert dependent surface growth first, or select it with its source.";
            if(removing.Contains(Text(item,"skeleton_id"))&&!removing.Contains(id))return "Detach this armature's meshes first, or select them together with the armature for deletion.";
            if(!removing.Contains(id))
            {
                foreach(var value in item.Get("modifiers").AsGodotArray())
                {
                    var modifier=value.AsGodotDictionary();
                    if(modifier.TryGetValue("cutter_id",out var cutter)&&removing.Contains(cutter.AsString()))return "Remove dependent Boolean modifiers before deleting their cutter.";
                }
                if(HasStructuralTarget(item.Get("structural").AsGodotDictionary(),removing))return "Remove dependent structural connections before deleting their target.";
                var parameters=item.Get("parameters").AsGodotDictionary();
                if(parameters.TryGetValue("_architecture_structure",out var structural)&&structural.VariantType==Variant.Type.Dictionary&&HasStructuralTarget(structural.AsGodotDictionary(),removing))return "Remove dependent structural connections before deleting their target.";
            }
            if(removing.Contains(Text(item,"parent_id"))&&!removing.Contains(id)&&!ModelDocumentOperations.Accessible(initial,item,true))return "Unlock and show child components before deleting their parent.";
        }
        Action(owner,"Delete components",()=>
        {
            var document=Doc(owner);var lookup=ModelDocumentOperations.Lookup(document);var detached=new Dictionary<string,Transform3D>();
            foreach(var item in lookup.Values)if(removing.Contains(Text(item,"parent_id"))&&!removing.Contains(Text(item,"id")))detached[Text(item,"id")]=ModelDocumentOperations.WorldTransform(lookup,item);
            foreach(var pair in detached){var item=lookup[pair.Key];item.Set("transform",pair.Value);item.Set("parent_id","");}
            FilterComponents(document,item=>!removing.Contains(Text(item,"id")));Selected(owner).Clear();ResetElements(owner);
        });return "";
    }
    private static bool HasStructuralTarget(Godot.Collections.Dictionary settings,HashSet<string> removing)
    {
        if(!settings.TryGetValue("structure_connections",out var raw)||raw.VariantType!=Variant.Type.Dictionary)return false;
        foreach(var pair in raw.AsGodotDictionary())
            if(pair.Value.VariantType==Variant.Type.Dictionary&&pair.Value.AsGodotDictionary().TryGetValue("target",out var target)&&removing.Contains(target.AsString()))return true;
        return false;
    }
    public void join_selected(RefCounted owner)
    {
        owner.Call("_invoke_pending_source_cancel");
        owner.Set("last_edit_error", "");
        void Reject(string message)=>owner.Set("last_edit_error",message);
        var target=Primary(owner);var selected=Selected(owner);if(target==null||selected.Count<2)return;var initial=ModelDocumentOperations.Lookup(Doc(owner));
        foreach(string id in selected)if(!initial.TryGetValue(id,out var item)||!ModelDocumentOperations.Accessible(initial,item,true)||item.Get("is_skeleton").AsBool()||item.Get("skin_mesh").As<Mesh>()!=null||item.Get("binding").As<Resource>()!=null||item.Get("growth").As<Resource>()!=null){Reject("Join requires visible, unlocked, unbound mesh components.");return;}
        var removed=new HashSet<string>(selected.Where(id=>id!=Text(target,"id")));
        foreach(var item in initial.Values)
        {
            string id=Text(item,"id");if(removed.Contains(id))continue;
            if(item.Get("growth").As<Resource>() is Resource growth&&removed.Contains(Text(growth,"source_id"))||removed.Contains(Text(item,"skeleton_id"))){Reject("Detach dependent growth or rig references before joining.");return;}
            if(id!=Text(target,"id")&&removed.Contains(Text(item,"parent_id"))&&!ModelDocumentOperations.Accessible(initial,item,true)){Reject("Unlock and show dependent children before joining.");return;}
            if(id!=Text(target,"id")&&removed.Contains(Text(item,"parent_id"))&&ModelDocumentOperations.Descendant(initial,Text(target,"id"),id)){Reject("Reparent intermediate components before joining these ancestors and descendants.");return;}
            foreach(var value in item.Get("modifiers").AsGodotArray()){var modifier=value.AsGodotDictionary();if(modifier.TryGetValue("cutter_id",out var cutter)&&removed.Contains(cutter.AsString())){Reject("Remove dependent Boolean modifiers before joining their cutter.");return;}}
            if(HasStructuralTarget(item.Get("structural").AsGodotDictionary(),removed)){Reject("Remove dependent structural connections before joining.");return;}
            var parameters=item.Get("parameters").AsGodotDictionary();if(parameters.TryGetValue("_architecture_structure",out var structural)&&structural.VariantType==Variant.Type.Dictionary&&HasStructuralTarget(structural.AsGodotDictionary(),removed)){Reject("Remove dependent structural connections before joining.");return;}
        }
        var evaluatedMeshes=new Dictionary<string,Resource>(StringComparer.Ordinal);
        try
        {
        var targetWorld=ModelDocumentOperations.WorldTransform(initial,target);
        if(!RigBindingGeometry.ValidTransform(targetWorld)){Reject("The join target has a singular or invalid world transform.");return;}
        foreach(string id in selected)
        {
            var item=initial[id];
            if(!RigBindingGeometry.ValidTransform(ModelDocumentOperations.WorldTransform(initial,item)))
            {Reject($"‘{Text(item,"title")}’ has a singular or invalid world transform.");return;}
            if(item.Get("mesh").As<Resource>()==null)continue;
            if(item.Get("geometry_source").AsGodotObject() is ArrayMesh original&&original.GetBlendShapeCount()>0)
            {Reject($"‘{Text(item,"title")}’ contains blend shapes that cannot be preserved when joining. Keep it separate or remove its shape targets first.");return;}
            var evaluated=_modifiers.EvaluateInDocument(item,initial);
            evaluatedMeshes[id]=evaluated;
            if(evaluated.HasMeta("boolean_error"))
            {Reject($"Cannot join ‘{Text(item,"title")}’: {evaluated.GetMeta("boolean_error").AsString()}");return;}
            var errors=_meshes.validate(evaluated,false);
            if(errors.Length>0){Reject($"Cannot join ‘{Text(item,"title")}’: {errors[0]}");return;}
        }
        if(evaluatedMeshes.Count==0){Reject("Select at least one mesh to join.");return;}
        Action(owner,"Join meshes",()=>
        {
            selected=Selected(owner);var document=Doc(owner);var lookup=ModelDocumentOperations.Lookup(document);Transform3D world=ModelDocumentOperations.WorldTransform(lookup,target);var mesh=new KiwiModelMesh();var materials=new Godot.Collections.Array<Material>();var worlds=lookup.ToDictionary(pair=>pair.Key,pair=>ModelDocumentOperations.WorldTransform(lookup,pair.Value));
            foreach(string id in selected)
            {
                var item = lookup[id];
                if (item.Get("mesh").As<Resource>() == null)
                    continue;
                var evaluated = evaluatedMeshes[id];
                int offset = materials.Count;
                var slots = ModelModifiers.Materials(item, evaluated).Duplicate();
                int highest = evaluated.Get("materials").AsInt32Array().DefaultIfEmpty(0).Max();
                while (slots.Count <= highest)
                    slots.Add(null!);
                _meshes.append_mesh(mesh, evaluated, world.AffineInverse() * worlds[id], offset);
                foreach (var material in slots)
                    materials.Add(material);
            }
            target.Set("mesh",mesh);target.Set("surface_materials",materials);target.Get("modifiers").AsGodotArray().Clear();target.Set("generator","");target.Set("geometry_source",default(Variant));target.Set("geometry_source_hash",-1L);var visited=new HashSet<string>();
            while(selected.Contains(Text(target,"parent_id"))){string parent=Text(target,"parent_id");if(!visited.Add(parent)){target.Set("parent_id","");break;}target.Set("parent_id",lookup.TryGetValue(parent,out var ancestor)?Text(ancestor,"parent_id"):"");}
            target.Set("transform",worlds.TryGetValue(Text(target,"parent_id"),out var parentWorld)?parentWorld.AffineInverse()*world:world);string targetId=Text(target,"id");
            foreach(var item in lookup.Values)if(item!=target&&selected.Contains(Text(item,"parent_id"))&&Text(item,"parent_id")!=targetId){item.Set("parent_id",targetId);item.Set("transform",world.AffineInverse()*worlds[Text(item,"id")]);}
            FilterComponents(document,item=>!selected.Contains(Text(item,"id"))||item==target);selected.Clear();selected.Add(targetId);ResetElements(owner);
        });
        }
        finally{foreach(var evaluated in evaluatedMeshes.Values)evaluated.Dispose();}
    }
}
