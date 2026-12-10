using Godot;
using System;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class DestructionMaterialOperations:RefCounted
{
    private readonly ActorPropertyOperations _properties=new();private readonly ActorDefinitionOperations _definitions=new();private readonly ActorDataOperations _data=new();private readonly ActorAnimationOperations _animation=new();private readonly DestructionDefinitionOperations _destruction=new();private static GArray Constants(string name)=>name switch { "FIELD_ROWS" => KiwiDestructionMaterial.FieldRows, "NAMES" => KiwiDestructionMaterial.Names, _ => KiwiDestructionMaterial.Visual };private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;private static Settings Values(Resource value)=>value.Get("values").AsGodotDictionary();
    private static Resource NewDefinition(string type,string title){var definition=new ActorObjectDefinition();definition.Set("type_id",new StringName(type));definition.Set("display_name",title);return definition;}
    public Resource definition(){var definition=NewDefinition("destruction_material","Destruction Material");var properties=definition.Get("properties").AsGodotArray();var family=_properties.create(new StringName("vfx_family"),"Debris effect family",0,true);family.Get("options").AsGodotDictionary().Merge(new Settings{["choices"]=new GArray{"Automatic","Glass / ceramic","Metal","Wood","Stone / concrete / dirt"},["group"]="Debris effects"});properties.Add(family);var effect=_properties.create(new StringName("vfx_preset"),"Default VFX preset",default,true);effect.Set("object_type",new StringName("debris_vfx"));effect.Get("options").AsGodotDictionary()["group"]="Debris effects";properties.Add(effect);foreach(var value in Constants("FIELD_ROWS")){var row=value.AsGodotArray();var hints=row[3].AsGodotDictionary();string key=row[0].AsString();var property=_properties.create(new StringName(key),row[1].AsString(),row[2],!Get(hints,"no_keyframes",false).AsBool());var options=property.Get("options").AsGodotDictionary();options.Merge(hints);options["group"]="Physical material";if(key is "yield_energy" or "fracture_energy" or "stiffness" or "tensile" or "compressive" or "shear" or "plastic_limit"){options["group"]="Advanced";options["visible_when"]=new Settings{["property"]="advanced",["values"]=new GArray{true}};}properties.Add(property);}foreach(string key in new[]{"interior","exterior"}){var property=_properties.create(new StringName(key),key=="interior"?"Fracture interior":"Associated exterior",default,true);property.Set("object_type",new StringName("material"));property.Set("options",new Settings{["default"]=default(Variant),["group"]="Appearance association",["accepted_object_types"]=new GArray{"material","shader_material","natural_material"}});properties.Add(property);}return definition;}
    public Resource preset(int index){index=Math.Clamp(index,0,8);var data=_definitions.create_object(definition());var values=Values(data);values[new StringName("vfx_family")]=new[]{1,2,2,3,4,4,4,1,4}[index];values[new StringName("debris_friction")]=new[]{.35,.4,.45,.6,.8,.85,.4,.4,.9}[index];values[new StringName("debris_restitution")]=new[]{.45,.2,.25,.15,.08,.05,.35,.25,.7}[index];values[new StringName("material_name")]=Constants("NAMES")[index];values[new StringName("material_id")]=_data.new_id();string[] names={"strength","toughness","bendability","hardness","brittleness","density","branching","irregularity","fragment_size"};double[][] recipes={new[]{8.0,90,40,16,45,28,20,18,35},new[]{3.0,120,55,25,14,8,25,4,100},new[]{.03,.45,.65,.15,.02,.03,.65,.015,.98},new[]{12.0,100,45,12,80,35,12,90,2},new[]{.98,.08,.12,.55,.88,.8,.3,.99,.01},new[]{2500.0,7850,2700,650,2600,2400,1100,2300,1000},new[]{.95,.1,.2,.15,.4,.7,.2,.8,.05},new[]{.05,.2,.2,.05,.9,.7,.3,.12,.15},new[]{.3,1.2,1,1.6,1.2,.7,1,.45,1.8}};for(int i=0;i<names.Length;i++)values[new StringName(names[i])]=recipes[i][index];values[new StringName("anisotropy")]=index==3?.92:0.0;return data;}
    private Resource? Reference(Variant value)=>value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Resource reference&&ActorDataOperations.ScriptIs(reference,"res://scripts/actors/core/actor_object_reference.gd")?_animation.resolve_reference(reference):null;
    // A region can target a sphere, an explicitly chosen source surface,
    // or their intersection. Slots are ordered; a missing material falls through.
    internal static readonly string[] RegionSlots={"destruction_region","destruction_region_2","destruction_region_3","destruction_region_4"};
    internal Resource? region(Settings values,Vector3 point,int surface=-1)
    {
        foreach(string key in RegionSlots)
        {
            var region=Reference(Get(values,key));if(region==null)continue;
            var settings=Values(region);int required=Get(settings,"surface_index",-1).AsInt32();
            if(required>=0&&required!=surface)continue;
            if(Get(settings,"limit_to_radius",true).AsBool()&&point.DistanceTo(Get(settings,"center",Vector3.Zero).AsVector3())>Math.Max(0,Get(settings,"radius",.5).AsDouble()))continue;
            if(Reference(Get(settings,"material"))!=null)return region;
        }
        return null;
    }
    internal bool has_surface_regions(Settings values)
    {
        foreach(string key in RegionSlots){var region=Reference(Get(values,key));if(region!=null&&Get(Values(region),"surface_index",-1).AsInt32()>=0)return true;}
        return false;
    }
    public Resource? resolve(Settings values,Vector3 point,int surface=-1)
    {
        var matched=region(values,point,surface);
        if(matched!=null)return Reference(Get(Values(matched),"material"));
        var explicitValue=Reference(Get(values,"destruction_material"));
        if(explicitValue!=null)return explicitValue;
        var visual=Reference(Get(values,"material"));return visual!=null?Reference(Get(Values(visual),"damage_material")):null;
    }
    internal void apply_region(Settings operation,Resource region)
    {
        var settings=Values(region);
        if(Get(settings,"limit_to_radius",true).AsBool())
        {
            operation["region_enabled"]=true;
            operation["region_center"]=Get(settings,"center",Vector3.Zero);
            operation["region_radius"]=Get(settings,"radius",.5);
        }
        int surface=Get(settings,"surface_index",-1).AsInt32();
        if(surface>=0)operation["region_surface"]=surface;
    }
    public Resource region_definition(){var definition=NewDefinition("destruction_region","Damage Material Region");var properties=definition.Get("properties").AsGodotArray();properties.Add(_properties.create(new StringName("center"),"Center (actor local)",Vector3.Zero,true));properties.Add(_properties.create(new StringName("radius"),"Region radius (m)",.5,true));properties.Add(_properties.create(new StringName("limit_to_radius"),"Limit to spherical region",true,true));var surface=_properties.create(new StringName("surface_index"),"Source surface index (-1 = all)",-1,false);surface.Get("options").AsGodotDictionary().Merge(new Settings{["min"]=-1,["max"]=1024,["step"]=1});properties.Add(surface);var material=_properties.create(new StringName("material"),"Physical material",default,true);material.Set("object_type",new StringName("destruction_material"));properties.Add(material);return definition;}
    public Variant physical(Variant value){if(value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Resource resource){if(ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_reference.gd"))return physical(Reference(value) is Resource reference?Variant.From(reference):default);if(ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_data.gd")){var result=new Settings();var visual=Constants("VISUAL");foreach(var entry in Values(resource))if(!visual.Contains(entry.Key.ToString()))result[entry.Key.ToString()]=physical(entry.Value);return result;}}return value;}
    public Settings response(Resource material,Settings impact,Settings cell,double thickness)
    {
        var values=Values(material);double strength=Math.Max(.01,Get(values,"strength",8).AsDouble()),toughness=Math.Max(.01,Get(values,"toughness",3).AsDouble()),brittle=Math.Clamp(Get(values,"brittleness",.98).AsDouble(),0,1),bend=Math.Clamp(Get(values,"bendability",.03).AsDouble(),0,1);var axis=Get(values,"grain_direction",Vector3.Up).AsVector3().Normalized();var normal=impact["normal"].AsVector3();double anisotropy=Math.Clamp(Get(values,"anisotropy",0).AsDouble(),0,1),directional=Mathf.Lerp(1,.25+Math.Abs(normal.Dot(axis))*.75,anisotropy),scale=Math.Clamp(thickness,.03,2)*directional,energy=Math.Max(0,impact["energy"].AsDouble());bool advanced=Get(values,"advanced",false).AsBool();double yieldEnergy=advanced?Get(values,"yield_energy",3).AsDouble():strength*Mathf.Lerp(.7,.15,bend),failure=advanced?Get(values,"fracture_energy",14).AsDouble():strength+toughness*(1+bend*3);if(advanced){yieldEnergy*=Math.Max(.01,Get(values,"compressive",1).AsDouble());failure*=Math.Max(.01,Get(values,"tensile",1).AsDouble());}scale*=1+Get(values,"rate_sensitivity",0).AsDouble()*Math.Sqrt(energy)*.05;double damage=Get(cell,"damage",0).AsDouble();if(energy>strength*scale*.02)damage+=energy*Get(values,"accumulation",.7).AsDouble()/Math.Max(.01,Get(values,"fatigue",.4).AsDouble()*(advanced?Get(values,"shear",1).AsDouble():1));cell["damage"]=damage;double accumulated=energy+damage*.3;int kind=accumulated>=failure*scale?(brittle>.4?2:0):accumulated>=strength*scale&&brittle>.55?3:energy>=yieldEnergy*scale*.08?9:-1;if(kind<0){if(!cell.ContainsKey("stage"))cell["stage"]="undamaged";return new Settings();}var operation=_destruction.operation(kind,0);operation["position"]=Get(impact,"local_point",Vector3.Zero);operation["direction"]=normal;operation["amount"]=Math.Min(advanced?Get(values,"plastic_limit",.3).AsDouble():.6,energy/Math.Max(.01,Get(values,"hardness",12).AsDouble())*Math.Max(.04,bend)*(1-brittle*.7)/Math.Max(.1,Get(values,"stiffness",1).AsDouble())/Math.Max(.1,directional));if(kind==3){operation["amount"]=Math.Max(.02,thickness*Math.Clamp(accumulated/(failure*scale),.05,.9));operation["radius"]=Math.Max(.05,thickness*.6);}bool elastic=energy<yieldEnergy*scale||bend>.9;operation["elastic"]=elastic;operation["seed"]=Get(values,"seed",31).AsInt64();operation["anisotropy"]=anisotropy;operation["grain_direction"]=axis;operation["irregularity"]=Get(values,"irregularity",.1).AsDouble();operation["branching"]=Get(values,"branching",.9).AsDouble();operation["pieces"]=Math.Clamp((int)Math.Round(3+operation["branching"].AsDouble()*10/Math.Max(.1,Get(values,"fragment_size",.4).AsDouble()),MidpointRounding.AwayFromZero),2,16);cell["stage"]=kind is 0 or 2?"fractured":kind==3?"cracked":elastic?"elastic":"plastic";return operation;
    }
}
