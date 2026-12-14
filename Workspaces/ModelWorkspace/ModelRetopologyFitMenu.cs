using Godot;

public partial class ModelWorkspaceOperations
{
    private static void ShowRetopologyFit(Control workspace, KiwiModelViewport viewport)
    {
        if (viewport.session is not { } session ||
            session.primary() is not { mesh: not null, binding: null, skin_mesh: null } component ||
            !session.document.editable_component(component) ||
            !component.parameters.GetValueOrDefault("retopology_surface", false).AsBool())
        {
            Status(workspace, "Select an editable retopology mesh.");
            return;
        }
        var referenceId = component.parameters.GetValueOrDefault(ModelRetopologyFit.Reference, "").AsString();
        if (session.document.component(referenceId) == null && !ModelRetopologyFit.Active(component))
        {
            Status(workspace, "Use Refit Retopology Mesh to choose a reference first.");
            return;
        }
        var dialog = new ConfirmationDialog { Title = "Live Retopology Fit", OkButtonText = "Apply" };
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(330, 0) };
        dialog.AddChild(column);
        var enable = new CheckButton { Text = "Fit to saved reference", ButtonPressed = ModelRetopologyFit.Active(component) };
        column.AddChild(enable);
        var direction=new OptionButton {TooltipText="Search along vertex normals or use the nearest reference surface in any direction."};
        foreach(string label in new[]{"Closest on either side","Along vertex normals","Opposite vertex normals","Closest surface (any direction)"})direction.AddItem(label);
        direction.Select(Mathf.Clamp(component.parameters.GetValueOrDefault(ModelRetopologyFit.Direction,0).AsInt32(),0,3));
        column.AddChild(direction);
        var angle=new SpinBox {Prefix="Maximum angle ° ",MinValue=0,MaxValue=90,Step=1,
            Value=component.parameters.GetValueOrDefault(ModelRetopologyFit.Angle,90f).AsDouble(),
            TooltipText="Reject surfaces tilted farther from the retopology vertex normal. 90° accepts all angles."};
        column.AddChild(angle);
        var distance = new SpinBox { Prefix = "Search distance ", MinValue = .001, MaxValue = 100, Step = .001,
            Value = component.parameters.GetValueOrDefault(ModelRetopologyFit.Distance, .25f).AsDouble() };
        column.AddChild(distance);
        var offset = new SpinBox { Prefix = "Surface offset ", MinValue = -100, MaxValue = 100, Step = .001,
            Value = component.parameters.GetValueOrDefault(ModelRetopologyFit.Offset, viewport.RetopologyOffset).AsDouble() };
        column.AddChild(offset);
        var strength = new SpinBox { Prefix = "Fit strength ", MinValue = 0, MaxValue = 1, Step = .01,
            Value = component.parameters.GetValueOrDefault(ModelRetopologyFit.Strength, 1f).AsDouble(),
            TooltipText = "Blend between the authored mesh and the fitted reference surface." };
        column.AddChild(strength);
        workspace.AddChild(dialog);
        dialog.Confirmed += () =>
        {
            if (enable.ButtonPressed)
            {
                var reference = session.document.component(referenceId);
                if (reference == null || reference == component ||
                    !ModelRetopologyFit.CanReference(reference, ModelDocumentOperations.Lookup(session.document)))
                {
                    Status(workspace, "The saved reference is unavailable. Use Refit Retopology Mesh to select a reference first.");
                    dialog.QueueFree();
                    return;
                }
            }
            if (viewport.session == session && session.document.component(component.id) == component &&
                session.document.editable_component(component))
                session.action("Change live retopology fit", Callable.From(() =>
                {
                    component.parameters[ModelRetopologyFit.Enabled] = enable.ButtonPressed;
                    component.parameters[ModelRetopologyFit.Distance] = distance.Value;
                    component.parameters[ModelRetopologyFit.Offset] = offset.Value;
                    component.parameters[ModelRetopologyFit.Strength] = strength.Value;
                    component.parameters[ModelRetopologyFit.Direction] = direction.Selected;
                    component.parameters[ModelRetopologyFit.Angle] = angle.Value;
                }));
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();
    }
}
