using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentScatterOperations
{
    public Settings generate(Resource owner, Resource? terrain, Settings cancellation) =>
        Generate(owner, terrain, cancellation, null, Vector3.Up);

    // Habitat rolls are independent of position, palette and transform randomness.
    // Changing an ecological rule must not reroll the appearance of surviving IDs.
    private static double FilterRoll(ulong seed, uint salt)
    {
        uint x = unchecked((uint)seed + salt * 0x9e3779b9u);
        x = unchecked((x ^ (x >> 16)) * 0x7feb352du);
        x = unchecked((x ^ (x >> 15)) * 0x846ca68bu);
        return (x ^ (x >> 16)) / 4294967296.0;
    }

    internal Settings Generate(Resource owner, Resource? terrain, Settings cancellation, ScatterEcologyInput[]? reference, Vector3 sun)
    {
        ulong started=Time.GetTicksUsec();var batches=new Settings();var ids=new Settings();var placements=new Settings();var errors=validate(owner);
        if(terrain==null||errors.Length>0)return new Settings {["batches"]=batches,["count"]=0,["error"]=terrain==null?"Choose a terrain.":string.Join("\n",errors)};
        var scatter = owner as KiwiEnvironmentScatter;
        var densityField=scatter==null?null:new ScatterDensityField(scatter);
        var relations=scatter?.Relations().ToArray()??Array.Empty<ScatterRelation>();
        if(relations.Length>0&&(reference==null||reference.Length!=relations.Length||
            !reference.Select(input=>input.Rule).SequenceEqual(relations)))
            return new Settings {["batches"]=batches,["count"]=0,["error"]="A companion scatter layer is unavailable."};
        var ecology=(reference??Array.Empty<ScatterEcologyInput>()).Select(input=>
            (input.Rule, Neighbors: input.Rule.Canopy&&sun.Y<=.001f?null:
                new ScatterNeighbors(input.Points,input.Rule.Radius,input.Rule.Canopy?sun:Vector3.Zero))).ToArray();
        bool Rejected(Vector3 point,ulong candidateSeed,bool canopy)
        {
            for(int i=0;i<ecology.Length;i++)
            {
                var (rule,neighbors)=ecology[i];
                if(rule.Canopy!=canopy)continue;
                float pressure=rule.Mode switch
                {
                    0 => neighbors?.HasNearby(point)==true?1:0,
                    1 => neighbors?.HasNearby(point)==true?0:1,
                    2 => neighbors?.HasNearby(point)==true?0:1,
                    3 => neighbors?.HasNearby(point)==true?1:0,
                    4 => neighbors?.RootPressure(point)??0,
                    5 => 1-(neighbors?.RootPressure(point)??0),
                    _ => 0
                };
                float influence=pressure*rule.Strength;
                uint salt=i==0?(canopy?4u:2u):(uint)(16+i);
                if(influence>=1||influence>0&&FilterRoll(candidateSeed,salt)<influence)return true;
            }
            return false;
        }
        terrain.Call("prepare");long seed=owner.Get("seed").AsInt64();using var rng=new RandomNumberGenerator {Seed=unchecked((ulong)seed)};var bounds=owner.Get("region").AsRect2().Abs();var palette=owner.Get("palette").AsGodotArray();double totalWeight=0;var weights=new double[palette.Count];var masks=new Masks(owner);double patchScale=owner.Get("patch_scale").AsDouble(),patchStrength=owner.Get("patch_strength").AsDouble();using var noise=new FastNoiseLite {Seed=unchecked((int)seed),Frequency=(float)(1/Math.Max(.01,patchScale)),FractalOctaves=2};
        var species=new ScatterSpeciesHabitat?[palette.Count];
        var baseWeights=new double[palette.Count];
        for(int index=0;index<palette.Count;index++)
        {
            using var entry=palette[index].AsGodotDictionary();
            baseWeights[index]=Math.Max(0,Get(entry,"weight",1.0).AsDouble());
            totalWeight+=baseWeights[index];weights[index]=totalWeight;
            species[index]=ScatterSpeciesHabitat.Read(entry);
        }
        var variants=new ScatterVariantGroups(palette);
        if(!double.IsFinite(totalWeight))return new Settings {["batches"]=batches,["count"]=0,["error"]="Palette weights must have a finite total."};
        bool speciesHabitat=species.Any(profile=>profile!=null);
        bool speciesWater=species.Any(profile=>profile?.NeedsWater==true);
        bool speciesBiomes=species.Any(profile=>profile?.Biomes.Length>0);
        bool speciesGround=species.Any(profile=>profile?.NeedsGround==true);
        bool speciesLight=species.Any(profile=>profile?.NeedsLight==true);
        bool speciesRoughness=species.Any(profile=>profile?.NeedsRoughness==true);
        var eligibleWeights=new double[palette.Count];
        int desired=(int)Math.Min(Math.Clamp(owner.Get("budget").AsInt32(),1,20000),Math.Max(0,Math.Round(bounds.Area*Math.Max(0,owner.Get("density").AsDouble()),MidpointRounding.AwayFromZero))),count=0,attempts=0,maxAttempts=Math.Min(200000,Math.Max(100,desired*20));double spacing=Math.Max(.001,owner.Get("minimum_distance").AsDouble());
        bool useAnchors=owner.Get("use_anchors").AsBool(),align=owner.Get("align_normal").AsBool();var anchors=owner.Get("anchor_points").AsGodotArray().Select(value=>value.AsTransform3D()).ToArray();var anchorIds=owner.Get("anchor_ids").AsStringArray();if(useAnchors){desired=Math.Min(Math.Clamp(owner.Get("budget").AsInt32(),1,20000),anchors.Length);maxAttempts=anchors.Length;}
        ScatterCandidateGrid? grid=null;
        ScatterMeshSurface? mesh=null;
        if(scatter?.GridActive==true)
        {
            ScatterCandidateGrid.TryCreate(bounds,scatter.grid_spacing,seed,out grid);
            desired=(int)Math.Min(desired,grid!.Count);maxAttempts=(int)Math.Min(maxAttempts,grid.Count);
        }
        if(scatter?.MeshSurface==true)
        {
            mesh=new ScatterMeshSurface(scatter.mesh_surface_faces);
            desired=(int)Math.Min(Math.Clamp(scatter.budget,1,20000),Math.Max(0,Math.Round(mesh.Area*scatter.density,MidpointRounding.AwayFromZero)));
            maxAttempts=Math.Min(200000,Math.Max(100,desired*20));
        }
        var clusters=new Vector2[Math.Clamp(owner.Get("cluster_count").AsInt32(),0,4096)];for(int index=0;index<clusters.Length;index++)clusters[index]=bounds.Position+new Vector2(rng.Randf(),rng.Randf())*bounds.Size;
        int domain=owner.Get("surface_domain").AsInt32();bool caveDomain=domain is >=1 and <=3;var caves=new List<TerrainCaveField>();if(caveDomain){using var operations=new TerrainCaveOperations();foreach(var value in terrain.Get("caves").AsGodotArray()){var cave=value.As<Resource>();if(cave==null||!cave.Get("enabled").AsBool())continue;operations.prepare(cave);caves.Add(new TerrainCaveField(cave));}if(caves.Count==0)return new Settings {["batches"]=new Settings(),["count"]=0,["error"]="Cave scatter requires an enabled cave."};}
        using var sampler=new EnvironmentTerrainSampler(terrain);var occupied=new ScatterPlacementGrid(spacing,domain>0);var paint=owner.Get("paint_regions").AsGodotArray().Select(value=>value.AsVector3()).ToArray();var erase=owner.Get("erase_regions").AsGodotArray().Select(value=>value.AsVector3()).ToArray();var overrides=owner.Get("overrides").AsGodotDictionary();
        int groundFilter = domain == 0 ? scatter?.ground_filter ?? 0 : 0;
        var ground = groundFilter == 0 && (!speciesGround||caveDomain) ? Array.Empty<float>() : TerrainMaterialLayers.Coverage(terrain);
        float[] erosionField=Array.Empty<float>();
        int erosionFilter=domain==0?scatter?.terrain_erosion_filter??0:0;
        if(erosionFilter>0)
        {
            string fieldName=erosionFilter==1?"erosion":erosionFilter==2?"deposition":"accumulation";
            var derived=terrain.Get("derived_fields").AsGodotDictionary();
            foreach(var value in terrain.Get("erosion").AsGodotArray())
            {
                var operation=value.As<Resource>();
                if(operation==null||!operation.Get("enabled").AsBool()||!derived.TryGetValue(operation.Get("operation_id"),out var entry)||entry.VariantType!=Variant.Type.Dictionary)continue;
                var data=entry.AsGodotDictionary();
                if(!data.TryGetValue(fieldName,out var field)||field.VariantType!=Variant.Type.PackedFloat32Array)continue;
                var values=field.AsFloat32Array();if(values.Length!=sampler.N*sampler.N)continue;
                if(erosionField.Length==0)erosionField=new float[values.Length];
                for(int i=0;i<values.Length;i++)
                {
                    if((i&8191)==0&&Get(cancellation,"enabled",false).AsBool()&&WorldGenerationCallbacks.Cancelled(cancellation))return new Settings { ["batches"]=new Settings(),["count"]=0,["error"]="Generation canceled." };
                    if(float.IsFinite(values[i]))erosionField[i]+=values[i];
                }
            }
        }
        var sunlight = domain == 0 ? scatter?.sunlight_range ?? new Vector2(0, 1) : new Vector2(0, 1);
        bool filterLight = sunlight != new Vector2(0, 1);
        var temperatureRange=owner.Get("temperature_range").AsVector2();var humidityRange=owner.Get("humidity_range").AsVector2();var shoreRange=owner.Get("shore_range").AsVector2();var waterRange=owner.Get("water_depth_range").AsVector2();var heightRange=owner.Get("height_range").AsVector2();var slopeRange=owner.Get("slope_range").AsVector2();var biomeIds=owner.Get("biome_ids").AsStringArray();double minimumBiome=owner.Get("minimum_biome_weight").AsDouble(),clusterRadius=Math.Max(.001,owner.Get("cluster_radius").AsDouble());var yaw=owner.Get("yaw_range").AsVector2();var scales=owner.Get("scale_range").AsVector2();int heightMode=owner.Get("anchor_height_mode").AsInt32();bool canCancel=Get(cancellation,"enabled",false).AsBool();using var candidateHash=new GArray {seed,0};using var emptyOverride=new Settings();var batchLists=new Dictionary<int,GArray>();var idLists=new Dictionary<int,GArray>();
        float Climate(float[] field,int index,Vector2 point)
        {
            if(index>=field.Length)return float.NaN;
            return field.Length==sampler.N*sampler.N&&sampler.Inside(point)?sampler.ScalarField(field,point):field[index];
        }
        bool Outside(float value,Vector2 limits)=>float.IsFinite(value)&&(value<limits.X||value>limits.Y);
        void Publish(string identity, int selected, Transform3D pose)
        {
            if(!batchLists.TryGetValue(selected,out var batch))
            {
                batch=new GArray();var identities=new GArray();
                batchLists[selected]=batch;idLists[selected]=identities;batches[selected]=batch;ids[selected]=identities;
            }
            batch.Add(pose);idLists[selected].Add(identity);
            placements[identity]=new Settings {["transform"]=pose,["palette"]=selected};
            occupied.Add(pose.Origin);count++;
        }
        // Locked authored poses are independent of procedural candidate enumeration:
        // changing seed, region, budget, paint or habitat may not delete them.
        foreach (var key in overrides.Keys.OrderBy(value => value.AsString(), StringComparer.Ordinal))
        {
            if (canCancel && count % 128 == 0 && WorldGenerationCallbacks.Cancelled(cancellation))
                return new Settings {["batches"]=new Settings(),["count"]=0,["error"]="Generation canceled."};
            using var entry = overrides[key].AsGodotDictionary();
            if (!Get(entry,"locked",false).AsBool() || Get(entry,"deleted",false).AsBool()) continue;
            int slot = Math.Clamp(Get(entry,"palette",0).AsInt32(),0,palette.Count-1);
            Publish(key.AsString(),slot,entry["transform"].AsTransform3D());
        }
        if(totalWeight<=0 && count==0)return new Settings {["batches"]=batches,["count"]=0,["error"]="Palette weights must have a positive total for procedural placement."};
        desired = Math.Max(desired,count);
        var diagnostics=new ScatterDiagnosticTrace();
        int reserved = 0, densityMasked=0;
        var reservedIds = new GArray();
        while(totalWeight>0&&count+reserved<desired&&attempts<maxAttempts)
        {
            if(attempts%(domain>0?8:128)==0&&canCancel&&WorldGenerationCallbacks.Cancelled(cancellation))return new Settings {["batches"]=new Settings(),["count"]=0,["error"]="Generation canceled."};
            attempts++;
            long cell=grid?.Cell(attempts-1)??-1;
            string seedText=seed.ToString(CultureInfo.InvariantCulture);
            string identity=useAnchors&&anchorIds.Length>0?anchorIds[attempts-1]:grid!=null?
                seedText+":grid:"+cell.ToString(CultureInfo.InvariantCulture):mesh!=null?
                seedText+":mesh:"+attempts.ToString(CultureInfo.InvariantCulture):seedText+":"+attempts.ToString(CultureInfo.InvariantCulture);
            candidateHash[1]=useAnchors||grid!=null||mesh!=null?Variant.From(identity):Variant.From(attempts);ulong candidateSeed=unchecked((ulong)Hash(candidateHash));rng.Seed=candidateSeed;var replacement=overrides.TryGetValue(identity,out var overridden)?overridden.AsGodotDictionary():emptyOverride;
            if (placements.ContainsKey(identity)) continue;
            bool suppressed = Get(replacement, "deleted", false).AsBool();
            if (suppressed && !Get(replacement, "reserve_slot", false).AsBool()) continue;
            var point=bounds.Position+new Vector2(rng.Randf(),rng.Randf())*bounds.Size;
            if(grid!=null)point=grid.Point(cell,scatter!.grid_jitter,rng);
            else if(clusters.Length>0)point=clusters[rng.RandiRange(0,clusters.Length-1)]+Vector2.FromAngle((float)(rng.Randf()*Math.Tau))*(float)Math.Sqrt(rng.Randf())*(float)clusterRadius;
            if(useAnchors)point=new Vector2(anchors[attempts-1].Origin.X,anchors[attempts-1].Origin.Z);
            var surfaceHit=caveDomain?CaveSurface(sampler,rng,caves,domain):mesh!=null?mesh.Sample(rng):((Vector3 Position,Vector3 Normal)?)null;
            if(domain>0){if(surfaceHit==null)continue;point=new Vector2(surfaceHit.Value.Position.X,surfaceHit.Value.Position.Z);}
            if(!bounds.HasPoint(point)||masks.Included.Length>0&&!masks.Included.Any(polygon=>Geometry2D.IsPointInPolygon(point,polygon))||masks.Excluded(point))continue;
            if (groundFilter != 0 && !replacement.ContainsKey("transform"))
            {
                float coverage = sampler.GroundPaint(ground, point);
                if ((groundFilter == 1 ? 1 - coverage : coverage) < scatter!.ground_coverage) continue;
            }
            if(patchScale>0&&patchStrength>0){double coverage=Mathf.SmoothStep(-.35,.35,noise.GetNoise2Dv(point)),probability=Mathf.Lerp(1,coverage,patchStrength);if(FilterRoll(candidateSeed,1)>probability)continue;}
            bool permitted=paint.Length==0;foreach(var area in paint)if(point.DistanceTo(new Vector2(area.X,area.Y))<=area.Z){permitted=true;break;}if(!permitted)continue;foreach(var area in erase)if(point.DistanceTo(new Vector2(area.X,area.Y))<=area.Z){permitted=false;break;}if(!permitted)continue;
            if(ecology.Length>0&&!replacement.ContainsKey("transform")&&Rejected(new Vector3(point.X,0,point.Y),candidateSeed,false))continue;
            if(!caveDomain&&!sampler.Inside(point))continue;double elevation=domain>0?surfaceHit!.Value.Position.Y:sampler.Height(point);var normal=domain>0?surfaceHit!.Value.Normal:sampler.Normal(point);int sampleIndex=sampler.Index(point);
            if(erosionFilter>0&&!replacement.ContainsKey("transform"))
            {
                double amount=sampler.ScalarField(erosionField,point);
                var range=scatter!.terrain_erosion_range;double falloff=scatter.terrain_erosion_falloff;
                if(amount<range.X||amount>range.Y)
                {
                    if(falloff<=0)continue;
                    double distance=amount<range.X?range.X-amount:amount-range.Y;
                    double t=Math.Clamp(1-distance/falloff,0,1);
                    double probability=t*t*(3-2*t);
                    if(probability<=0||FilterRoll(candidateSeed,3)>probability)continue;
                }
            }
            if(ecology.Length>0&&!replacement.ContainsKey("transform"))
            {
                float surfaceY=useAnchors&&heightMode!=0
                    ?anchors[attempts-1].Origin.Y+(heightMode==1?(float)elevation:0):(float)elevation;
                if(Rejected(new Vector3(point.X,surfaceY,point.Y),candidateSeed,true))continue;
            }
            float temperature=Climate(sampler.Temperature,sampleIndex,point);
            float humidity=Climate(sampler.Humidity,sampleIndex,point);
            float shore=Climate(sampler.Shore,sampleIndex,point);
            bool unsuitable=Outside(temperature,temperatureRange)||Outside(humidity,humidityRange)||Outside(shore,shoreRange);double waterDepth=0;
            if(speciesWater||waterRange.X>0||waterRange.Y<1000000)
            {
                bool nearby=domain>0;var position=(point/sampler.Dimensions+Vector2.One*.5f)*(sampler.N-1);var waterCell=(Vector2I)position.Floor();for(int z=0;z<2;z++)for(int x=0;x<2;x++){int index=Math.Clamp(waterCell.X+x,0,sampler.N-1)+Math.Clamp(waterCell.Y+z,0,sampler.N-1)*sampler.N;if(index<sampler.Depths.Length&&sampler.Depths[index]>0)nearby=true;}if(nearby)waterDepth=sampler.WaterDepth(new Vector3(point.X,(float)(elevation+.001),point.Y));
            }
            if(mesh!=null&&waterDepth>0)waterDepth=Math.Max(0,waterDepth-Math.Max(0,elevation-sampler.Height(point)));
            if(waterDepth<waterRange.X||waterDepth>waterRange.Y)unsuitable=true;if(unsuitable)continue;double slope=Mathf.RadToDeg(Math.Acos(Math.Clamp(domain>0?Math.Abs(normal.Y):normal.Y,-1,1)));if(elevation<heightRange.X||elevation>heightRange.Y||slope<slopeRange.X||slope>slopeRange.Y)continue;
            float exposure=float.NaN;
            if(filterLight||speciesLight)
            {
                exposure=caveDomain?0:sampler.DirectLight(point,elevation,normal,sun);
                if(filterLight&&!replacement.ContainsKey("transform")&&(exposure<sunlight.X||exposure>sunlight.Y))continue;
            }
            float groundCoverage=speciesGround&&!caveDomain?sampler.GroundPaint(ground,point):float.NaN;
            float roughness=speciesRoughness&&!caveDomain?sampler.Roughness(point):float.NaN;
            Dictionary<string,double>? biome=null;
            if(speciesBiomes||biomeIds.Length>0)
                biome=caveDomain?sampler.CaveBiome(surfaceHit!.Value.Position):sampler.Biome(point);
            var diagnosticPoint=new Vector3(point.X,(float)elevation,point.Y);
            double layerSuitability=1;
            if(biomeIds.Length>0)
            {
                layerSuitability=0;foreach(string id in biomeIds)if(biome!.TryGetValue(id,out double value))layerSuitability+=value;
                if(layerSuitability<minimumBiome||FilterRoll(candidateSeed,5)>Math.Clamp(layerSuitability,0,1))
                {diagnostics.Biome(diagnosticPoint,(float)Math.Clamp(layerSuitability,0,1));continue;}
            }
            var sample=new ScatterHabitatSample(temperature,humidity,shore,(float)waterDepth,(float)elevation,(float)slope,biome,groundCoverage,exposure,roughness);
            double localWeight=totalWeight;var localWeights=weights;
            if(speciesHabitat&&!replacement.ContainsKey("palette"))
            {
                localWeight=0;double best=0;
                for(int i=0;i<species.Length;i++)
                {
                    double suitability=species[i]?.Score(sample)??1;
                    if(baseWeights[i]>0)best=Math.Max(best,suitability);
                    localWeight+=baseWeights[i]*suitability;eligibleWeights[i]=localWeight;
                }
                diagnostics.Biome(diagnosticPoint,(float)Math.Clamp(layerSuitability*best,0,1));
                if(localWeight<=0||FilterRoll(candidateSeed,6)>best)continue;
                localWeights=eligibleWeights;
            }
            else diagnostics.Biome(diagnosticPoint,(float)Math.Clamp(layerSuitability,0,1));
            double speciesRoll=Math.Min(rng.Randf(),.99999994f);
            double choice=speciesRoll*localWeight;int selected=0;
            if(variants.Active)selected=variants.Select(speciesRoll,FilterRoll(candidateSeed,9),localWeights,sample);
            else while(selected<localWeights.Length-1&&choice>=localWeights[selected])selected++;
            selected=Math.Clamp(Get(replacement,"palette",selected).AsInt32(),0,palette.Count-1);
            var profile=species[selected];
            // Terrain uses planar spacing; caves use full 3D separation so wall
            // and multi-level cave decorations can coexist above each other.
            var surfacePosition = new Vector3(point.X, (float)elevation, point.Y);
            if(useAnchors&&heightMode!=0)surfacePosition.Y=anchors[attempts-1].Origin.Y+(heightMode==1?(float)elevation:0);
            if(profile!=null)surfacePosition+=normal*profile.Offset;
            var spacingPosition = replacement.TryGetValue("transform", out var authoredPose)
                ? authoredPose.AsTransform3D().Origin : surfacePosition;
            if (!occupied.CanPlace(spacingPosition)) continue;
            if (suppressed)
            {
                occupied.Add(spacingPosition);
                reserved++;
                reservedIds.Add(identity);
                continue;
            }
            // Mask the deterministic, spaced candidate pool without backfilling
            // elsewhere. Painting one patch cannot reshuffle unpainted regions.
            if(densityField is {Active:true}&&!replacement.ContainsKey("transform"))
            {
                float weight=densityField.Evaluate(point,selected);
                diagnostics.Density(surfacePosition,weight);
                if(weight<=0||(weight<1&&FilterRoll(candidateSeed,7)>=weight))
                {
                    occupied.Add(spacingPosition);reserved++;densityMasked++;continue;
                }
            }
            else diagnostics.Density(surfacePosition,1);
            float alignment=profile is {Alignment:>=0}?profile.Alignment:align?1:0;
            var rotation=new Quaternion(Vector3.Up,normal);
            var basis=alignment<=0?Basis.Identity:alignment>=1?new Basis(rotation):new Basis(Quaternion.Identity.Slerp(rotation,alignment));
            if(useAnchors)basis*=anchors[attempts-1].Basis;
            basis*=new Basis(Vector3.Up,(float)Mathf.DegToRad((double)rng.RandfRange(yaw.X,yaw.Y)));
            float scale=rng.RandfRange((float)Math.Max(.001,Math.Min(scales.X,scales.Y)),(float)Math.Max(.001,Math.Max(scales.X,scales.Y)));
            basis*=Basis.FromScale((profile?.GrowthScale(sample)??Vector3.One)*scale);
            var pose=Get(replacement,"transform",new Transform3D(basis,surfacePosition)).AsTransform3D();
            Publish(identity,selected,pose);
            if(!replacement.ContainsKey("transform"))diagnostics.Normal(surfacePosition,normal);
        }
        int remaining = desired - reserved;
        return new Settings {["batches"]=batches,["ids"]=ids,["placements"]=placements,["reserved_ids"]=reservedIds,["density_masked"]=densityMasked,["diagnostics"]=diagnostics.Export(),["count"]=count,["requested"]=remaining,["attempts"]=attempts,["milliseconds"]=(Time.GetTicksUsec()-started)/1000.0,["error"]="",["warning"]=count==remaining?"":$"Placed {count} / {remaining}: spacing or habitat rules prevented denser placement."};
    }
}
