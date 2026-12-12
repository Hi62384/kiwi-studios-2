using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class EnvironmentClimateInspectorTest : Node
{
    private int _checks;
    private void Check(bool value,string label){if(!value)throw new Exception(label);_checks++;GD.Print("PASS ",label);}
    private async Task Settle(){for(int i=0;i<8;i++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);}
    public override async void _Ready()
    {
        Control? workspace=null;
        try
        {
            workspace=new KiwiEnvironmentWorkspace();AddChild(workspace);await Settle();
            var session=workspace.Get("session").As<RefCounted>();Resource Document()=>session.Get("document").As<Resource>();Resource Climate()=>Document().Get("climate").As<Resource>();
            void Show(){var parent=workspace.Get("properties").As<VBoxContainer>();foreach(Node child in parent.GetChildren()){parent.RemoveChild(child);child.QueueFree();}workspace.Call("_climate_properties");}
            SpinBox Number(string label)=>workspace.FindChildren("*","SpinBox",true,false).OfType<SpinBox>().First(n=>n.GetParent().GetChildren().OfType<Label>().Any(t=>t.Text==label));
            Show();int count=session.Get("_undo").AsGodotArray().Count;double temperature=Climate().Get("temperature").AsDouble();Number("Temperature (°C)").Value=temperature+3;
            Check(Math.Abs(Climate().Get("temperature").AsDouble()-temperature-3)<.001&&session.Get("_undo").AsGodotArray().Count==count+1,"Climate number control makes one validated undoable edit");
            session.Call("undo");Check(Math.Abs(Climate().Get("temperature").AsDouble()-temperature)<.001,"Climate inspector undo restores authored state");session.Call("redo");Check(Math.Abs(Climate().Get("temperature").AsDouble()-temperature-3)<.001,"Climate inspector redo restores changed value");await Settle();Show();
            var weather = workspace.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
                .Single(button => button.ItemCount == 8 && button.GetItemText(7) == "Hail");
            int previousWeather = Climate().Get("weather").AsInt32();
            weather.EmitSignal(OptionButton.SignalName.ItemSelected, 7L);
            Check(Climate().Get("weather").AsInt32() == 7, "The global weather chooser authors Hail");
            session.Call("undo");
            Check(Climate().Get("weather").AsInt32() == previousWeather, "Undo restores the previous weather");
            await Settle();Show();
            var menu=workspace.FindChildren("*","MenuButton",true,false).OfType<MenuButton>().First(b=>b.Text=="＋ Add weather region");menu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed,2);
            Check(Climate().Get("regions").AsGodotArray().Count==1&&Climate().Get("regions").AsGodotArray()[0].AsGodotDictionary()["shape"].AsString()=="Ellipsoid","Region menu adds selected shape");await Settle();Show();Number("Ellipsoid diameter X").Value=46;
            Check(Climate().Get("regions").AsGodotArray()[0].AsGodotDictionary()["size"].AsVector3().IsEqualApprox(new Vector3(46,80,80)),"Ellipsoid dimensions edit independently");await Settle();Show();Number("Local intensity").Value=.4;
            Check(Math.Abs(Climate().Get("regions").AsGodotArray()[0].AsGodotDictionary()["overrides"].AsGodotDictionary()["weather_intensity"].AsDouble()-.4)<.001,"Region intensity control updates nested overrides");
            await Settle();
            Show();
            menu = workspace.FindChildren("*", "MenuButton", true, false).OfType<MenuButton>().First(b => b.Text == "＋ Add weather region");
            menu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 3);
            Godot.Collections.Dictionary Shelter() => Climate().Get("regions").AsGodotArray()[1].AsGodotDictionary();
            Check(Shelter()["shape"].AsString() == "Box" && Mathf.IsEqualApprox(Shelter()["precipitation_shelter"].AsDouble(), 1) &&
                !Shelter()["overrides"].AsGodotDictionary().ContainsKey("weather"), "Shelter preset leaves the inherited weather intact");
            await Settle();
            Show();
            Number("Height").Value = 3.5;
            Check(Shelter()["size"].AsVector3().IsEqualApprox(new Vector3(12, 3.5f, 12)), "Shelter height is independent of width and depth");
            await Settle();
            Show();
            Number("Block precipitation").Value = .45;
            Check(Mathf.IsEqualApprox(Shelter()["precipitation_shelter"].AsDouble(), .45), "Shelter amount can be edited in the workspace");
            session.Call("undo");
            Check(Mathf.IsEqualApprox(Shelter()["precipitation_shelter"].AsDouble(), 1), "Undo restores the shelter amount");
            await Settle();
            Show();
            var geometry = workspace.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
                .First(toggle => toggle.Text == "Solid geometry blocks precipitation");
            geometry.ButtonPressed = true;
            Check(Climate().Get("precipitation_geometry_occlusion").AsBool(), "Climate inspector enables precipitation occlusion by solid geometry");
            session.Call("undo");
            Check(!Climate().Get("precipitation_geometry_occlusion").AsBool(), "Undo restores the original precipitation occlusion mode");
            await Settle();
            Show();
            workspace.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
                .First(toggle => toggle.Text == "Snow cover").ButtonPressed = true;
            Check(Climate().Get("ground_snow_enabled").AsBool(), "Climate inspector enables ground snow");
            await Settle();
            Show();
            workspace.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
                .First(toggle => toggle.Text == "Snow on generated roofs").ButtonPressed = true;
            Check(Climate().Get("roof_snow_enabled").AsBool(), "Roof snow has its own editable climate setting");
            session.Call("undo");
            Check(!Climate().Get("roof_snow_enabled").AsBool(), "Undo restores the roof snow setting");
            await Settle();
            Show();
            Number("Melt rate").Value = 1.8;
            Check(Mathf.IsEqualApprox(Climate().Get("ground_melt_rate").AsDouble(), 1.8), "Snow melt is editable in the inspector");
            session.Call("undo");
            Check(Mathf.IsEqualApprox(Climate().Get("ground_melt_rate").AsDouble(), .15), "Undo restores the original snow melt rate");
            await Settle();Show();
            menu=workspace.FindChildren("*","MenuButton",true,false).OfType<MenuButton>().First(b=>b.Text=="＋ Add weather region");
            menu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed,6);
            Godot.Collections.Dictionary Mask()=>Climate().Get("regions").AsGodotArray()[2].AsGodotDictionary();
            Check(Mask()["shape"].AsString()=="PaintedMask" && Mask()["coverage_values"].AsFloat32Array().Length==25,
                "Region menu creates editable painted terrain coverage");
            await Settle();Show();
            var cell=workspace.FindChildren("*","Button",true,false).OfType<Button>().First(b=>b.TooltipText=="Cycle local weather coverage");
            cell.EmitSignal(Button.SignalName.Pressed);
            Check(Mask()["coverage_values"].AsFloat32Array()[0]==0,"Painting a mask cell changes the authored field");
            session.Call("undo");
            Check(Mask()["coverage_values"].AsFloat32Array()[0]==1,"Undo restores authored mask coverage");
            session.Call("redo");
            Check(Mask()["coverage_values"].AsFloat32Array()[0]==0,"Redo restores the painted cell");
            await Settle();Show();
            menu=workspace.FindChildren("*","MenuButton",true,false).OfType<MenuButton>().First(b=>b.Text=="＋ Add weather region");
            menu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed,7);
            Godot.Collections.Dictionary Volume()=>Climate().Get("regions").AsGodotArray()[3].AsGodotDictionary();
            Check(Volume()["shape"].AsString()=="CustomVolume" && Volume()["coverage_values"].AsFloat32Array().Length==125,
                "Region menu creates an editable layered custom volume");
            await Settle();Show();
            var slice=workspace.FindChildren("*","OptionButton",true,false).OfType<OptionButton>()
                .Single(b=>b.ItemCount==5 && b.GetItemText(0)=="Height slice 1/5");
            slice.EmitSignal(OptionButton.SignalName.ItemSelected,2L);
            var volumeCell=workspace.FindChildren("*","Button",true,false).OfType<Button>()
                .Where(b=>b.TooltipText=="Cycle local weather coverage").Skip(25).First();
            volumeCell.EmitSignal(Button.SignalName.Pressed);
            Check(Volume()["coverage_values"].AsFloat32Array()[50]==0 && Volume()["coverage_values"].AsFloat32Array()[0]==1,
                "Custom volume editor changes only the selected height slice");
            await Settle();var panel=workspace.Get("properties").As<VBoxContainer>();foreach(Node node in panel.GetChildren()){panel.RemoveChild(node);node.QueueFree();}workspace.Call("_environment_properties");
            double energy=Document().Get("sunlight").AsGodotDictionary()["energy"].AsDouble();Number("Sun energy").Value=energy+1;Check(Math.Abs(Document().Get("sunlight").AsGodotDictionary()["energy"].AsDouble()-energy-1)<.001,"Lighting energy control updates authored sunlight");session.Call("undo");Check(Math.Abs(Document().Get("sunlight").AsGodotDictionary()["energy"].AsDouble()-energy)<.001,"Lighting control undo restores authored sunlight");
            session.Get("_undo").AsGodotArray().Clear();session.Get("_redo").AsGodotArray().Clear();workspace.QueueFree();workspace=null;await Settle();GD.Print("CLIMATE INSPECTOR: ",_checks," checks");GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());workspace?.QueueFree();await Settle();GetTree().Quit(1);}
    }
}
