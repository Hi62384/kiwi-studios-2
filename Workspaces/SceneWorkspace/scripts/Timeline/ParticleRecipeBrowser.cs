using Godot;
using System;
using System.Linq;

internal static class ParticleRecipeBrowser
{
    internal static void Open(Window owner, bool canvasSpace, Action<int> apply)
    {
        var dialog = new ConfirmationDialog { Name = "ParticleRecipeBrowser", Title = "Particle Effects", OkButtonText = "Add effect" };
        owner.AddChild(dialog);
        var body = new HBoxContainer { CustomMinimumSize = new Vector2(620, 350) };
        body.AddThemeConstantOverride("separation", 12);
        dialog.AddChild(body);
        var sidebar = new VBoxContainer { CustomMinimumSize = new Vector2(175, 0) };
        body.AddChild(sidebar);
        var search = new LineEdit { Name = "SearchRecipes", PlaceholderText = "Search effects" };
        sidebar.AddChild(search);
        var categories = new OptionButton { Name = "RecipeCategory", FitToLongestItem = false };
        categories.AddItem("All categories");
        foreach (string category in Enumerable.Range(0, ParticleEffectRecipes.Titles.Length)
            .Select(ParticleEffectRecipes.Category).Distinct().OrderBy(name => name))
            categories.AddItem(category);
        categories.Select(0);
        sidebar.AddChild(categories);
        var recipes = new ItemList { Name = "Recipes", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        sidebar.AddChild(recipes);

        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        body.AddChild(right);
        var preview = new ParticleRecipePreview { Name = "RecipePreview", CanvasSpace = canvasSpace,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        right.AddChild(preview);
        var footer = new HBoxContainer();
        right.AddChild(footer);
        var name = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        footer.AddChild(name);
        var replay = new Button { Text = "↺ Replay", TooltipText = "Restart the effect preview" };
        replay.Pressed += preview.Restart;
        footer.AddChild(replay);

        int selected = -1;
        void Select(int row)
        {
            selected = row >= 0 ? recipes.GetItemMetadata(row).AsInt32() : -1;
            preview.ShowRecipe(selected);
            name.Text = selected < 0 ? "No matching effects" : ParticleEffectRecipes.Titles[selected];
            dialog.GetOkButton().Disabled = replay.Disabled = selected < 0;
        }
        void Filter()
        {
            string word = search.Text.Trim();
            string category = categories.GetItemText(categories.Selected);
            int match = -1;
            recipes.Clear();
            for (int i = 0; i < ParticleEffectRecipes.Titles.Length; i++)
            {
                string title = ParticleEffectRecipes.Titles[i], group = ParticleEffectRecipes.Category(i);
                if (categories.Selected > 0 && group != category ||
                    !title.Contains(word, StringComparison.OrdinalIgnoreCase) &&
                    !group.Contains(word, StringComparison.OrdinalIgnoreCase)) continue;
                int row = recipes.AddItem(title);
                recipes.SetItemMetadata(row, i);
                if (selected == i) match = row;
            }
            if (match < 0 && recipes.ItemCount > 0) match = 0;
            if (match >= 0) recipes.Select(match);
            Select(match);
        }
        recipes.ItemSelected += row => Select((int)row);
        categories.ItemSelected += _ => Filter();
        search.TextChanged += _ => Filter();
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (selected >= 0) apply(selected);
            dialog.QueueFree();
        };
        Filter();
        dialog.PopupCentered();
        search.GrabFocus();
    }
}
