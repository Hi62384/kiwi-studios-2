using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class SceneControlsTest
{
    private async Task InspectorTabs()
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1440, 1000);
        window.GuiEmbedSubwindows = true;
        string folder = ProjectSettings.GlobalizePath($"user://inspector_tabs_{ActorData.new_id()}");
        string projectPath = folder.PathJoin(".proj/Project.tres");
        DirAccess.MakeDirRecursiveAbsolute(projectPath.GetBaseDir().PathJoin(".trash"));
        using var project = Project.create("Inspector tab verification");
        if (ResourceSaver.Save(project, projectPath) != Error.Ok) throw new InvalidOperationException("Could not save isolated project.");
        project.TakeOverPath(projectPath);
        StaticData.set_loaded_project(project);
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        AddChild(main);
        ActorTimeline? model = null;
        async Task Settle(int count = 5)
        {
            for (int i = 0; i < count; i++) await Frame();
        }
        try
        {
            await Settle(10);
            var tabs = (ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs");
            var editor = (ActorTimelineEditor)tabs.timeline!;
            model = editor.model;
            var inspector = editor.inspector!;
            var shape = editor.registry.get_definition("basic_shape_2d")!;
            var clip = model.create_actor(shape, 0)!;
            var actor = model.actor_for_id(clip.actor_id)!;
            await Settle();
            Vector2 originalSize = inspector.Size;
            Button MainTab(string tab) => inspector._main_buttons[tab].As<Button>();
            Button Section(string page) => inspector._sections[page].AsGodotDictionary()["button"].As<Button>();
            T Find<T>(string name) where T : Control => (T)inspector.FindChild(name, owned: false);
            async Task Click(Button button)
            {
                var point = button.GetGlobalTransformWithCanvas() * (button.Size * 0.5f);
                using var motion = new InputEventMouseMotion { Position = point, GlobalPosition = point };
                window.PushInput(motion, true);
                using var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = point, GlobalPosition = point, Pressed = true };
                window.PushInput(down, true);
                await Frame();
                using var up = (InputEventMouseButton)down.Duplicate();
                up.Pressed = false;
                window.PushInput(up, true);
                await Settle();
            }
            Check(inspector.main_tabs.Visible && inspector._main_buttons.Count == 2, "Inspector displays two main tabs");
            Check(MainTab("Actor").Text == "Actor" && MainTab("Properties").Text == "Properties", "The main tabs are Actor and Properties");
            Check(new[] { "Actor/General", "Actor/Transform", "Actor/Layout" }.All(key => inspector._sections.ContainsKey(key)),
                "Actor currently shows shared identity, transform and layout options");
            Check(inspector._sections.ContainsKey("Properties/Shape") && inspector._sections.ContainsKey("Properties/Appearance"),
                "Properties displays separate actor-specific sections");
            Check(inspector._main_tab == "Properties" && inspector._section == "Shape", "New actors open their type-specific properties");
            await Click(MainTab("Actor"));
            Check(inspector._main_tab == "Actor" && inspector._section == "Transform", "Clicking Actor opens the transform section");
            var position = Find<DragNumber>("position_0");
            Check(position.IsVisibleInTree() && !Find<OptionButton>("shape_choice").IsVisibleInTree(), "The selected section alone shows its fields");
            var transform = Section("Actor/Transform");
            Check(transform.GetGlobalRect().End.X <= inspector.content_scroll.GetGlobalRect().Position.X, "The section rail is left of the property content");
            await Click(Section("Actor/General"));
            Check(inspector._section == "General" && Find<Control>("ActorName").IsVisibleInTree() && !position.IsVisibleInTree(),
                "The section rail opens the name editor");
            await Click(transform);
            position.Value = 24;
            Check(actor.get_value("position").AsVector3().X == 24, "Transform fields remain editable");
            model.undo();
            Check(actor.get_value("position").AsVector3().X == 0, "Tabbed inspector edits undo");
            model.redo();
            Check(position.Value == 24 && inspector._section == "Transform", "Redo refreshes the value and preserves the section");
            var diamond = Find<Button>("position_keyframe");
            diamond.ButtonPressed = true;
            diamond.EmitSignal(BaseButton.SignalName.Pressed);
            Check(actor.animation_track(new[] { "position" }) != null, "Shared transform controls remain keyframeable");

            inspector.Size = new Vector2(originalSize.X, 250);
            await Settle();
            inspector.scroll_vertical = 75;
            await Settle();
            Check(inspector.scroll_vertical > 0, "Long property sections scroll independently");
            Vector2 mainPosition = inspector.main_tabs.GlobalPosition;
            Vector2 railPosition = inspector.section_scroll.GlobalPosition;
            inspector.scroll_vertical = 95;
            await Settle();
            Check(inspector.main_tabs.GlobalPosition == mainPosition && inspector.section_scroll.GlobalPosition == railPosition,
                "Scrolling values leaves both tab bars fixed");
            int scroll = inspector.scroll_vertical;
            inspector.select_section("Layout");
            await Settle();
            Check(inspector.scroll_vertical == 0 && Find<Control>("size_0").IsVisibleInTree(), "New section starts at its own scroll offset");
            inspector.select_section("Transform");
            await Settle();
            Check(Math.Abs(inspector.scroll_vertical - scroll) <= 1, "Returning to a section restores its scroll");
            inspector.select_main_tab("Properties");
            inspector.select_section("Appearance");
            await Settle();
            var material = Find<ActorResourceSlot>("material_resource");
            Check(!position.IsVisibleInTree() && material.IsVisibleInTree(), "Properties displays the material resource");
            Check(material.Size.X > inspector.content_scroll.Size.X * 0.8f, "Resource fields use the available width");
            inspector.select_main_tab("Actor");
            await Settle();
            Check(inspector._section == "Transform" && Math.Abs(inspector.scroll_vertical - scroll) <= 1,
                "Each tab remembers its section and scroll offset");
            inspector.select_main_tab("Properties");
            await Settle();
            Check(inspector._section == "Appearance", "Properties remembers its selected section");
            var other = model.create_actor(editor.registry.get_definition("point_3d")!, 6)!;
            await Settle();
            Check(inspector._main_tab == "Actor" && inspector._section == "Transform", "Actors with only shared settings start in Actor");
            inspector.select_main_tab("Properties");
            await Settle();
            Check(inspector._empty_section?.Visible == true && !inspector.section_scroll.Visible, "Empty Properties tab omits irrelevant sections");
            model.select(clip.id);
            await Settle();
            Check(inspector._main_tab == "Properties" && inspector._section == "Appearance", "Actor reselect restores navigation");
            inspector._rebuild_selected();
            await Settle();
            Check(inspector._main_tab == "Properties" && inspector._section == "Appearance", "Inspector rebuild preserves navigation");
            model.select(other.id);
            await Settle();
            Check(inspector._main_tab == "Properties" && inspector._empty_section?.Visible == true, "Explicit empty-tab choice persists per actor");
            model.select(clip.id);
            await Settle();
            using var captured = editor.capture_scene_data();
            string statePath = folder.PathJoin("InspectorState.tres");
            Check(ResourceSaver.Save(captured.inspector_state, statePath) == Error.Ok, "Inspector navigation saves with the scene");
            using var loaded = ResourceLoader.Load<ActorInspectorState>(statePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.main_tab_for(actor.id) == "Properties" && loaded.section_for(actor.id, "Properties") == "Appearance",
                "Reopening restores both inspector navigation tabs");
            Check(Math.Abs(loaded.page_scroll_for(actor.id, "Actor", "Transform") - scroll) <= 1, "Reopening restores per-section scroll");

            using var custom = new ActorDefinition {
                type_id = "inspector_fixture_2d", display_name = "Inspector fixture", runtime_scene = shape.runtime_scene, icon = shape.icon,
                properties = new Godot.Collections.Array<ActorProperty>(shape.properties)
            };
            for (int index = 0; index < 28; index++)
            {
                var property = ActorProperty.create($"extra_{index}", "Extra value", 1.0, true);
                property.options["group"] = $"Extra {index}";
                custom.properties.Add(property);
            }
            var repeated = ActorProperty.create("repeated_appearance", "Repeated group", 2.0, true);
            repeated.options["group"] = "Appearance";
            custom.properties.Add(repeated);
            Check(editor.registry.register(custom), "Register a many-section actor");
            var customClip = model.create_actor(custom, 12)!;
            await Settle();
            var appearance = inspector._sections["Properties/Appearance"].AsGodotDictionary()["content"].As<Control>();
            Check(inspector._sections.Count == 33 && appearance.FindChild("repeated_appearance", owned: false) != null,
                "Repeated groups share a section without losing their controls");
            var rail = inspector.section_scroll.GetVScrollBar();
            Check(rail.MaxValue > rail.Page, "Many section tabs have an independent scrollbar");
            inspector.select_section("Extra 27");
            await Settle();
            Check(Find<Control>("extra_27").IsVisibleInTree(), "Distant sections remain reachable");
            Rect2 last = Section("Properties/Extra 27").GetGlobalRect();
            Rect2 railRect = inspector.section_scroll.GetGlobalRect();
            Check(last.Position.Y >= railRect.Position.Y - 1 && last.End.Y <= railRect.End.Y + 1, "Selecting a deep section scrolls its tab into view");
            inspector.section_scroll.ScrollVertical = 1000;
            await Settle();
            Check(inspector.content_scroll.GetGlobalRect().Size.X > 150, "A long section list preserves property width");

            model.select(clip.id);
            await Settle();
            inspector.Size = originalSize;
            inspector.select_main_tab("Actor");
            inspector.select_section("Transform");
            await Settle();
            Check(Find<Control>("position_0").GetGlobalRect().End.X <= inspector.GetGlobalRect().End.X + 1, "Transform controls fit a narrow inspector");
            Check((inspector.GetGlobalTransformWithCanvas() * inspector.Size).X <= window.Size.X + 1, "Inspector fits the application window");
            if (DisplayServer.GetName() != "headless")
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var actorImage = window.GetTexture().GetImage();
                actorImage.SavePng("user://actor_inspector_tabs_actor.png");
            }
            inspector.select_main_tab("Properties");
            inspector.select_section("Appearance");
            await Settle();
            if (DisplayServer.GetName() != "headless")
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var propertiesImage = window.GetTexture().GetImage();
                propertiesImage.SavePng("user://actor_inspector_tabs_properties.png");
            }
            string imagePath = folder.PathJoin("Preview.png");
            using var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
            image.Fill(Colors.Coral);
            image.SavePng(imagePath);
            inspector.inspect_file_resource(imagePath);
            await Settle();
            Check(inspector._inspecting_file && !inspector.main_tabs.Visible && !inspector.section_scroll.Visible, "File preview uses the content area without actor tabs");
            model.select(customClip.id);
            await Settle();
            Check(inspector.main_tabs.Visible && !inspector._inspecting_file && inspector._actor?.id == customClip.actor_id,
                "Actor selection restores navigation after a file preview");
            model.select("");
            await Settle();
            Check(!inspector.main_tabs.Visible && !inspector.section_scroll.Visible, "Clearing actor selection clears actor navigation");
        }
        finally
        {
            model?.history.ClearHistory();
            main.QueueFree();
            await Settle();
            StaticData.set_loaded_project(null);
        }
    }
}
