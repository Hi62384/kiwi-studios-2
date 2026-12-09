using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

public partial class TransformationRendererOperations
{
    private static Vector2 EffectivePivot(Resource state,Resource? key)
    {
        if(key!=null)
        {
            var overrides=key.Get("transform_overrides").AsGodotDictionary();
            if(overrides.TryGetValue("pivot",out var value)&&value.VariantType==Variant.Type.Vector2&&value.AsVector2().IsFinite())
                return value.AsVector2().Clamp(Vector2.Zero,Vector2.One);
        }
        return state.Get("pivot").AsVector2();
    }
    private static void UpdateRevealPath(ShaderMaterial material, Settings view, Vector2[] path)
    {
        int count = Math.Min(path.Length, 64);
        var points = path.AsSpan(0, count);
        if (view.TryGetValue("uploaded_reveal_path", out var previous) &&
            points.SequenceEqual(previous.AsVector2Array())) return;

        material.SetShaderParameter("path_count", count);
        view["uploaded_reveal_path"] = points.ToArray();
        if (count < 2) return;
        foreach (Vector2 point in points)
            if (!point.IsFinite())
            {
                material.SetShaderParameter("path_count", 0);
                return;
            }

        var buffer = new Vector2[64];
        points.CopyTo(buffer);
        var distances = new float[64];
        for (int index = 1; index < count; index++)
            distances[index] = distances[index - 1] + buffer[index - 1].DistanceTo(buffer[index]);
        // A path whose points all coincide has no direction to travel. Let
        // the shader use point growth until the artist moves a path point.
        if (!float.IsFinite(distances[count - 1]) || distances[count - 1] <= 1e-6f)
        {
            material.SetShaderParameter("path_count", 0);
            return;
        }
        material.SetShaderParameter("path_points", buffer);
        material.SetShaderParameter("path_distances", distances);
        material.SetShaderParameter("path_length", distances[count - 1]);
    }

    public void sync(Node owner,RefCounted session,double time,Settings samples)
    {
        (owner as KiwiTransformationRenderer)?.BeginLiveArtworkFrame();
        (owner.Get("cache").AsGodotObject() as KiwiTransformationMorphCache)?.BeginTextureFrame();
        long started=System.Diagnostics.Stopwatch.GetTimestamp();int visibleComponents=0,meshUpdates=0,reusedPairs=0,pairRequests=0,drawIndex=0;bool fallbackUsed=false,missingFields=false,maskFailure=false;var viewport=owner.Get("viewport").As<SubViewport>();var document=session.Get("document").As<Resource>();viewport.Size=document.Get("canvas_size").AsVector2I();var live=new HashSet<string>();var visiblePairs=new HashSet<string>(StringComparer.Ordinal);var pendingPairs=new List<(Resource First, Resource Last, Resource? Key)>();owner.Set("status","");var views=owner.Get("views").AsGodotDictionary();var cache=owner.Get("cache").As<Node>();using var cachedPairs=cache.Get("entries").AsGodotDictionary();using var morphOperations=new TransformationMorphOperations();
        foreach(var raw in document.Get("components").AsGodotArray())
        {
            if(raw.AsGodotObject() is not KiwiTransformationComponent item||!GodotObject.IsInstanceValid(item))
            {owner.Set("status","A transformation component is missing or invalid.");continue;}
            string id=item.Get("id").AsString();
            if(string.IsNullOrEmpty(id)||!live.Add(id))
            {owner.Set("status","A transformation component has a missing or duplicate ID.");continue;}
            if(!views.TryGetValue(id,out var existing)){var created=new MeshInstance2D {Material=new ShaderMaterial {Shader=owner.Get("shader").As<Shader>()}};viewport.AddChild(created);existing=new Settings {["node"]=created};views[id]=existing;}var view=existing.AsGodotDictionary();var node=view["node"].As<MeshInstance2D>();if(node.GetIndex()!=drawIndex)viewport.MoveChild(node,drawIndex);drawIndex++;var eventState=EvaluateEvents(document,id,time,item);if(!item.Get("visible").AsBool()||!eventState["visible"].AsBool()){node.Visible=false;continue;}var sample=samples.TryGetValue(id,out var sampled)?sampled.AsGodotDictionary():session.Call("sampled",item,time).AsGodotDictionary();var a=sample["a"].As<Resource>();var b=sample["b"].As<Resource>();var key=sample["key"].As<Resource>();if(a==null||b==null){node.Visible=false;continue;}if(!GodotObject.IsInstanceValid(a.Get("artwork").AsGodotObject())||!GodotObject.IsInstanceValid(b.Get("artwork").AsGodotObject())){node.Visible=false;owner.Set("status","A transformation state is missing its artwork layer.");continue;}if(owner is KiwiTransformationRenderer liveRenderer && document is KiwiTransformationImage2D liveDocument){a=liveRenderer.ResolveLiveArtwork((KiwiTransformationState)a,liveDocument);b=liveRenderer.ResolveLiveArtwork((KiwiTransformationState)b,liveDocument);}double t=sample["t"].AsDouble();t=double.IsFinite(t)?Math.Clamp(t,0,1):0;string mode=key!=null?key.Get("mode").AsString():"Step";string geometryPair="";bool morph=false,revealReplace=false;int growth=0;var prepared=new Settings();
            if(a!=b&&mode is not "Step" and not "Crossfade")
            {
                string pairId=cache.Call("signature",a,b,Variant.From(key)).AsString();
                string basisId=cache.Call("signature",a,b,default(Variant)).AsString();
                string transitionId=key?.Get("id").AsString()??"";
                visiblePairs.Add(pairId);
                if(!view.TryGetValue("pair_id",out var previous)||previous.AsString()!=pairId)
                {
                    if(view.GetValueOrDefault("previous_basis","").AsString()!=basisId||
                        view.GetValueOrDefault("previous_transition","").AsString()!=transitionId)
                        foreach(string field in new[]{"previous_prepared","previous_pair","previous_basis","previous_transition"})view.Remove(field);
                    view["pair_id"]=pairId;
                    view["prepared"]=new Settings();
                }
                prepared=view.TryGetValue("prepared",out var cached)?cached.AsGodotDictionary():new Settings();
                if(prepared.Count>0)reusedPairs++;
                bool updating=false;
                string displayedPair=pairId;
                if(prepared.Count==0)
                {
                    pairRequests++;
                    if(cachedPairs.TryGetValue(pairId,out var ready))
                    {
                        prepared=ready.AsGodotDictionary();view["prepared"]=prepared;
                        if(prepared.TryGetValue("valid",out var valid)&&valid.AsBool())
                        {
                            view["previous_prepared"]=prepared;view["previous_pair"]=pairId;
                            view["previous_basis"]=basisId;view["previous_transition"]=transitionId;
                        }
                    }
                    else
                    {
                        pendingPairs.Add((a,b,key));
                        if(transitionId.Length>0&&view.GetValueOrDefault("previous_basis","").AsString()==basisId&&
                            view.GetValueOrDefault("previous_transition","").AsString()==transitionId&&
                            view.TryGetValue("previous_prepared",out var prior)&&prior.VariantType==Variant.Type.Dictionary)
                        {
                            prepared=prior.AsGodotDictionary();displayedPair=view["previous_pair"].AsString();updating=true;
                        }
                    }
                }
                if(prepared.Count==0)
                {
                    // An explicitly requested reveal can be rendered without
                    // correspondence data. Show it immediately instead of
                    // crossfading until asynchronous analysis completes.
                    // The full canvas is a conservative temporary bound; the
                    // prepared artwork bounds take over once available.
                    if(mode is "Reveal" or "Grow / Reveal")
                    {
                        growth=1;
                        revealReplace=true;
                        owner.Set("status","Preparing reveal bounds…");
                    }
                    else owner.Set("status","Preparing morph… temporary crossfade preview.");
                }
                else if(prepared["empty_a"].AsBool()!=prepared["empty_b"].AsBool())growth=prepared["empty_a"].AsBool()?1:-1;
                else if(mode is "Reveal" or "Grow / Reveal"){growth=1;revealReplace=true;}
                else if(prepared["valid"].AsBool())
                {
                    geometryPair=displayedPair;morph=true;
                    string method=prepared.TryGetValue("method",out var methodValue)?methodValue.AsString():"";
                    string reason=prepared["reason"].AsString();
                    owner.Set("status",updating?"Updating morph… showing previous correspondence.":
                        reason.Length>0&&reason!="Crossfade"?method+" · "+reason:method);
                }
                else owner.Set("status",prepared["reason"]);
                if(updating&&(growth!=0||revealReplace))owner.Set("status","Updating morph… showing previous correspondence.");
            }
            bool usesAssetKeys=!samples.ContainsKey(id)||sample.ContainsKey("next_key");
            var nextKey=sample.TryGetValue("next_key",out var nextKeyValue)?nextKeyValue.As<Resource>():null;
            var settings=TransformAtKeyed(a,b,t,key!=null?key.Get("turns").AsInt32():0,usesAssetKeys?key:null,usesAssetKeys?nextKey:null);var artworkA=Artwork(a);var artworkB=Artwork(b);var dimensions = artworkA.Get("dimensions").AsVector2().Max(artworkB.Get("dimensions").AsVector2());
            // Even a static or crossfade view must redraw when a shared
            // ImageTexture changes in place while the playhead is paused.
            if(cache is KiwiTransformationMorphCache textureWatch)
            {
                textureWatch.TextureRevision(artworkA.Get("texture").As<Texture2D>());
                textureWatch.TextureRevision(artworkB.Get("texture").As<Texture2D>());
            }
            if (node.Mesh == null
                || !view.TryGetValue("mesh_pair", out var previousPair) || previousPair.AsString() != geometryPair
                || !view.TryGetValue("mesh_dimensions", out var previousSize) || previousSize.AsVector2() != dimensions)
            {
                meshUpdates++;
                using var mapping = morph ? null : morphOperations.identity();
                // Every view owns the mesh created for it. Release the old
                // generated mesh as soon as the node switches to a new pair,
                // rather than retaining its GPU/managed resources until GC.
                var previousMesh = node.Mesh;
                node.Mesh = mesh_for(morph ? prepared : mapping!, dimensions);
                previousMesh?.Dispose();
                view["mesh_pair"] = geometryPair;
                view["mesh_dimensions"] = dimensions;
            }
            fallbackUsed|=node.Mesh!=null&&node.Mesh.HasMeta("correspondence_fallback");
            node.Transform=settings["transform"].AsTransform2D();node.Visible=item.Get("visible").AsBool()&&settings["opacity"].AsDouble()>.00001;if(node.Visible)visibleComponents++;var material=(ShaderMaterial)node.Material;void Set(string name,Variant value)=>material.SetShaderParameter(name,value);
            Set("yaw",InterpolateYaw(artworkA,artworkB,(float)t));
            Set("morph_delta_scale",node.Mesh!=null&&node.Mesh.HasMeta("morph_delta_scale")?node.Mesh.GetMeta("morph_delta_scale"):Variant.From(Vector2.Zero));
            var masks=eventState["masks"].AsGodotArray<Texture2D>();
            bool packedMasks=masks.Count>4;
            if(cache is KiwiTransformationMorphCache maskWatch)
                foreach(var mask in masks)maskWatch.TextureRevision(mask);
            if(packedMasks)
            {
                // Mask sets change when the playhead crosses a transfer, not
                // every frame. Reuse the GPU array while the set is unchanged.
                var versionedCache=cache as KiwiTransformationMorphCache;
                string maskKey=string.Join(",",System.Linq.Enumerable.Select(masks,mask=>
                    $"{(versionedCache!=null?versionedCache.TextureRevision(mask):mask.GetInstanceId().ToString())}:{mask.GetWidth()}x{mask.GetHeight()}"));
                bool priorFailure=view.GetValueOrDefault("transfer_mask_failed",false).AsBool();
                ulong failedAt=(ulong)Math.Max(0,view.GetValueOrDefault("transfer_mask_failed_at",0L).AsInt64());
                bool retry=priorFailure&&Time.GetTicksMsec()-failedAt>=2000;
                if(view.GetValueOrDefault("transfer_mask_key","").AsString()!=maskKey||retry)
                {
                    Set("transfer_mask_array",default(Variant));
                    if(view.TryGetValue("transfer_mask_array",out var previousMaskArray)&&previousMaskArray.AsGodotObject() is Texture2DArray oldMaskArray)
                        oldMaskArray.Dispose();
                    var array=TransformationTransferMaskArray.Create(masks);
                    view["transfer_mask_key"]=maskKey;
                    view["transfer_mask_array"]=array==null?default(Variant):Variant.From(array);
                    view["transfer_mask_failed"]=array==null;
                    view["transfer_mask_failed_at"]=(long)Time.GetTicksMsec();
                }
                if(view.GetValueOrDefault("transfer_mask_array",default(Variant)).AsGodotObject() is not Texture2DArray packed)
                {
                    node.Visible=false;
                    maskFailure=true;
                    continue;
                }
                Set("transfer_mask_array",packed);
            }
            else if(view.TryGetValue("transfer_mask_array",out var unusedArray)&&unusedArray.AsGodotObject() is Texture2DArray previousArray)
            {
                // Scrubbing before the fifth transfer should release the
                // potentially large array instead of keeping it alive for an
                // inactive region set.
                Set("transfer_mask_array",default(Variant));
                previousArray.Dispose();
                view.Remove("transfer_mask_array");view.Remove("transfer_mask_key");view.Remove("transfer_mask_failed");view.Remove("transfer_mask_failed_at");
            }
            Set("packed_transfer_masks",packedMasks);Set("mask_count",masks.Count);
            if(!packedMasks)for(int index=0;index<masks.Count;index++)Set("transfer_mask"+index,masks[index]);
            bool fields=prepared.TryGetValue("field_a",out var fieldA)&&TransformationMorphOperations.ValidField(fieldA)&&fieldA.AsGodotObject() is Texture2D&&prepared.TryGetValue("field_b",out var fieldB)&&TransformationMorphOperations.ValidField(fieldB)&&fieldB.AsGodotObject() is Texture2D;if(morph&&!fields)
            {
                missingFields=true;
                string stalePair=view.GetValueOrDefault("pair_id","").AsString();
                if(stalePair.Length>0)cachedPairs.Remove(stalePair);
                view["prepared"]=new Settings();
                foreach(string field in new[]{"previous_prepared","previous_pair","previous_basis","previous_transition"})view.Remove(field);
                pendingPairs.Add((a,b,key));
            }
            Set("has_fields",fields);Set("implicit_shape",morph&&prepared.TryGetValue("topology",out var topology)&&topology.AsBool());Set("feature_appearance",key!=null&&key.Get("appearance").AsString()=="Feature reveal"&&mode!="Crossfade");Set("topology_bias",key!=null?key.Get("topology_bias"):Variant.From(0.0));if(fields){Set("field_a",prepared["field_a"]);Set("field_b",prepared["field_b"]);}var origin=key!=null&&key.Get("origin_enabled").AsBool()?key.Get("morph_origin").AsVector2():EffectivePivot(growth==1?b:a,usesAssetKeys?(growth==1?nextKey:key):null);int revealKind=key!=null?Array.IndexOf(new[]{"Point","Path","Directional","Shape expansion"},key.Get("reveal_mode").AsString()):0;var path=key!=null?key.Get("reveal_path").AsVector2Array():Array.Empty<Vector2>();if(key!=null&&mode=="Reveal"&&path.Length>1)revealKind=1;Set("reveal_kind",revealKind);Set("direction",key!=null?Vector2.FromAngle(Mathf.DegToRad(key.Get("direction").AsSingle())):Vector2.Down);var bounds=prepared.TryGetValue(growth==1?"bounds_b":"bounds_a",out var foundBounds)?foundBounds.AsRect2():new Rect2(Vector2.Zero,Vector2.One);float radius=.001f;foreach(var point in new[]{bounds.Position,bounds.End,new Vector2(bounds.End.X,bounds.Position.Y),new Vector2(bounds.Position.X,bounds.End.Y)})radius=Math.Max(radius,origin.DistanceTo(point));Set("growth_radius",radius);Set("reveal_replace",revealReplace);var imageA=artworkA.Get("texture");var imageB=artworkB.Get("texture");Set("image_a",imageA);Set("image_b",imageB);Set("has_image_a",imageA.As<Texture2D>()!=null);Set("has_image_b",imageB.As<Texture2D>()!=null);Set("progress",t);Set("morph",morph?t:0);Set("dimensions",settings["dimensions"]);Set("opacity",settings["opacity"]);Set("growth",growth);Set("origin",origin);UpdateRevealPath(material,view,path);Set("path_width",key!=null?key.Get("reveal_width"):Variant.From(.3));
        }
        (owner as KiwiTransformationRenderer)?.EndLiveArtworkFrame();
        if(maskFailure)
            owner.Set("status","Transfer masks exceed the preview memory limit or could not be prepared.");
        else if (owner is KiwiTransformationRenderer liveOwner && liveOwner.LiveArtworkError.Length > 0)
            owner.Set("status", liveOwner.LiveArtworkError);
        else if(missingFields)
            owner.Set("status","Morph fields are unavailable; showing a simplified preview while they are rebuilt.");
        else if(fallbackUsed)
            owner.Set("status","Invalid correspondence; showing safe geometry. Adjust the guides or choose another transition.");
        TransformationMorphCacheOperations.RetainPendingPairs(cache, visiblePairs);
        using var requests = cache.Get("requests").AsGodotArray();
        foreach (var pair in pendingPairs)
        {
            if (requests.Count >= TransformationMorphCacheOperations.PendingPairLimit) break;
            cache.Call("get_pair", pair.First, pair.Last, Variant.From(pair.Key));
        }
        (cache as KiwiTransformationMorphCache)?.EndTextureFrame();
        var removed=new List<Variant>();foreach(var pair in views)if(!live.Contains(pair.Key.AsString())){ReleaseView(pair.Value.AsGodotDictionary());removed.Add(pair.Key);}foreach(var id in removed)views.Remove(id);
        double elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        owner.Set("preview_metrics", $"Last preview update: {elapsed:F2} ms CPU · {visibleComponents} visible components · {meshUpdates} mesh updates · {reusedPairs} prepared pairs reused · {pairRequests} pair cache lookups");
    }
}
