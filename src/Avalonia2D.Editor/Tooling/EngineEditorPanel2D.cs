using System.Globalization;
using System.Numerics;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Editor.Tooling;

/// <summary>
/// Embeddable desktop authoring panel backed directly by <see cref="EditorSession2D"/>.
/// It intentionally edits the live engine scene rather than maintaining a shadow editor model.
/// </summary>
public sealed class EngineEditorPanel2D : UserControl
{
    private readonly ListBox _hierarchy = new();
    private readonly ComboBox _parent = new();
    private readonly TextBox _name = new();
    private readonly CheckBox _enabled = new() { Content = "Enabled" };
    private readonly TextBox _positionX = NumericBox();
    private readonly TextBox _positionY = NumericBox();
    private readonly TextBox _rotation = NumericBox();
    private readonly TextBox _scaleX = NumericBox();
    private readonly TextBox _scaleY = NumericBox();
    private readonly TextBox _pivotX = NumericBox();
    private readonly TextBox _pivotY = NumericBox();
    private readonly TextBlock _components = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly ListBox _assets = new() { MaxHeight = 140 };
    private readonly TextBox _assetAlias = new();
    private readonly TextBox _assetType = new() { Text = "texture" };
    private readonly TextBox _assetKey = new();
    private HierarchyRow[] _rows = Array.Empty<HierarchyRow>();
    private EditorSession2D? _session;
    private bool _refreshing;

    public EngineEditorPanel2D()
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260, GridUnitType.Pixel) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var hierarchyPane = new StackPanel { Spacing = 6, Margin = new Avalonia.Thickness(8) };
        hierarchyPane.Children.Add(new TextBlock { Text = "Hierarchy" });
        var hierarchyButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        hierarchyButtons.Children.Add(Button("New", () => CreateEntity(false)));
        hierarchyButtons.Children.Add(Button("New child", () => CreateEntity(true)));
        hierarchyButtons.Children.Add(Button("Undo", () => { if (_session?.Commands.Undo() == true) Refresh(); }));
        hierarchyButtons.Children.Add(Button("Redo", () => { if (_session?.Commands.Redo() == true) Refresh(); }));
        hierarchyPane.Children.Add(hierarchyButtons);
        _hierarchy.SelectionChanged += OnSelectionChanged;
        hierarchyPane.Children.Add(_hierarchy);
        root.Children.Add(hierarchyPane);

        var inspector = new StackPanel { Spacing = 6, Margin = new Avalonia.Thickness(10) };
        inspector.Children.Add(new TextBlock { Text = "Inspector" });
        inspector.Children.Add(Labelled("Name", _name));
        inspector.Children.Add(_enabled);
        inspector.Children.Add(Labelled("Parent", _parent));
        inspector.Children.Add(VectorRow("Position", _positionX, _positionY));
        inspector.Children.Add(Labelled("Rotation (rad)", _rotation));
        inspector.Children.Add(VectorRow("Scale", _scaleX, _scaleY));
        inspector.Children.Add(VectorRow("Pivot", _pivotX, _pivotY));
        inspector.Children.Add(Button("Apply transform / properties", ApplyInspector));
        inspector.Children.Add(new TextBlock { Text = "Components" });
        inspector.Children.Add(_components);

        var validateButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        validateButtons.Children.Add(Button("Validate scene", ValidateScene));
        validateButtons.Children.Add(Button("Refresh", Refresh));
        inspector.Children.Add(validateButtons);
        inspector.Children.Add(_status);

        inspector.Children.Add(new TextBlock { Text = "Stable asset aliases" });
        _assets.SelectionChanged += OnAssetSelectionChanged;
        inspector.Children.Add(_assets);
        inspector.Children.Add(Labelled("Alias", _assetAlias));
        inspector.Children.Add(Labelled("Asset type", _assetType));
        inspector.Children.Add(Labelled("Resource key", _assetKey));
        var assetButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        assetButtons.Children.Add(Button("Set asset", ApplyAsset));
        assetButtons.Children.Add(Button("Remove asset", RemoveAsset));
        inspector.Children.Add(assetButtons);

        var scroll = new ScrollViewer { Content = inspector };
        Grid.SetColumn(scroll, 1);
        root.Children.Add(scroll);
        Content = root;
    }

    public EditorSession2D? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            if (_session is not null) _session.SelectionChanged -= OnSessionSelectionChanged;
            _session = value;
            if (_session is not null) _session.SelectionChanged += OnSessionSelectionChanged;
            Refresh();
        }
    }

    public void Refresh()
    {
        _refreshing = true;
        try
        {
            var session = _session;
            if (session is null)
            {
                _rows = Array.Empty<HierarchyRow>();
                _hierarchy.ItemsSource = null;
                _parent.ItemsSource = null;
                _assets.ItemsSource = null;
                ClearInspector("No editor session.");
                return;
            }

            var hierarchy = session.CaptureHierarchy();
            _rows = hierarchy.Select(item => new HierarchyRow(item.Node, item.Parent, new string(' ', Math.Max(0, item.Depth) * 2) + item.Name)).ToArray();
            _hierarchy.ItemsSource = _rows;
            _parent.ItemsSource = _rows;
            _assets.ItemsSource = session.Assets.Capture().Select(static item => new AssetRow(item.Alias, item.Reference)).ToArray();

            if (session.Selection.IsValid)
            {
                _hierarchy.SelectedItem = _rows.FirstOrDefault(row => row.Node == session.Selection);
            }
            RefreshInspector();
        }
        finally { _refreshing = false; }
    }

    private void CreateEntity(bool child)
    {
        var session = _session;
        if (session is null) return;
        var parent = child && session.Selection.IsValid ? session.Selection : session.Scene.World.Root;
        var entity = session.CreateEntity("New node", parent);
        session.Select(entity.Node);
        Refresh();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _session is null || _hierarchy.SelectedItem is not HierarchyRow row) return;
        _session.Select(row.Node);
    }

    private void OnSessionSelectionChanged(object? sender, EventArgs e) => RefreshInspector();

    private void RefreshInspector()
    {
        var session = _session;
        if (session is null || !session.Selection.IsValid || !session.Scene.World.IsAlive(session.Selection))
        {
            ClearInspector("Nothing selected.");
            return;
        }

        var node = session.Selection;
        var transform = session.Scene.World.GetTransform(node);
        _name.Text = session.Scene.World.GetName(node) ?? string.Empty;
        _enabled.IsChecked = session.Scene.World.GetEnabled(node);
        SetNumber(_positionX, transform.Position.X); SetNumber(_positionY, transform.Position.Y);
        SetNumber(_rotation, transform.Rotation);
        SetNumber(_scaleX, transform.Scale.X); SetNumber(_scaleY, transform.Scale.Y);
        SetNumber(_pivotX, transform.Pivot.X); SetNumber(_pivotY, transform.Pivot.Y);
        var parent = session.Scene.World.GetParent(node);
        _parent.SelectedItem = _rows.FirstOrDefault(row => row.Node == parent);
        var types = session.CaptureComponentNames(node);
        _components.Text = types.Length == 0 ? "none" : string.Join(", ", types);
        _status.Text = node.ToString();
    }

    private void ApplyInspector()
    {
        var session = _session;
        if (session is null || !session.Selection.IsValid) return;
        try
        {
            var node = session.Selection;
            var before = session.Scene.World.GetTransform(node);
            var transform = before with
            {
                Position = new Vector2(Parse(_positionX), Parse(_positionY)),
                Rotation = Parse(_rotation),
                Scale = new Vector2(Parse(_scaleX), Parse(_scaleY)),
                Pivot = new Vector2(Parse(_pivotX), Parse(_pivotY))
            };
            session.SetName(node, string.IsNullOrWhiteSpace(_name.Text) ? null : _name.Text.Trim());
            session.SetEnabled(node, _enabled.IsChecked == true);
            if (_parent.SelectedItem is HierarchyRow parent && parent.Node != node) session.SetParent(node, parent.Node);
            session.SetTransform(node, transform);
            _status.Text = "Applied.";
            Refresh();
        }
        catch (Exception exception) { _status.Text = exception.Message; }
    }

    private void ValidateScene()
    {
        if (_session is null) return;
        var issues = _session.ValidateScene();
        _status.Text = issues.Length == 0 ? "Scene validation passed." : string.Join("\n", issues.Select(static issue => $"{(issue.IsError ? "ERROR" : "WARN")} {issue.Code}: {issue.Message}"));
    }

    private void OnAssetSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _assets.SelectedItem is not AssetRow row) return;
        _assetAlias.Text = row.Alias;
        _assetType.Text = row.Reference.AssetType;
        _assetKey.Text = row.Reference.Key.Value;
    }

    private void ApplyAsset()
    {
        var session = _session;
        if (session is null) return;
        try
        {
            var alias = Required(_assetAlias.Text, "Alias");
            var type = Required(_assetType.Text, "Asset type");
            var key = Required(_assetKey.Text, "Resource key");
            session.Assets.Set(alias, new StableAssetReference2D(type, new ResourceKey2D(key)));
            _status.Text = $"Asset alias '{alias}' updated.";
            Refresh();
        }
        catch (Exception exception) { _status.Text = exception.Message; }
    }

    private void RemoveAsset()
    {
        var session = _session;
        if (session is null) return;
        var alias = _assets.SelectedItem is AssetRow selected ? selected.Alias : _assetAlias.Text?.Trim();
        if (string.IsNullOrWhiteSpace(alias)) { _status.Text = "Select an asset alias or enter its name."; return; }
        _status.Text = session.Assets.Remove(alias) ? $"Asset alias '{alias}' removed." : $"Asset alias '{alias}' was not found.";
        Refresh();
    }

    private void ClearInspector(string status)
    {
        _name.Text = string.Empty; _enabled.IsChecked = false; _parent.SelectedItem = null;
        _positionX.Text = _positionY.Text = _rotation.Text = _scaleX.Text = _scaleY.Text = _pivotX.Text = _pivotY.Text = string.Empty;
        _components.Text = "none"; _status.Text = status;
    }

    private static TextBox NumericBox() => new() { MinWidth = 90 };
    private static Button Button(string text, Action action) { var button = new Button { Content = text }; button.Click += (_, _) => action(); return button; }
    private static Control Labelled(string label, Control control)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = label }); panel.Children.Add(control); return panel;
    }
    private static Control VectorRow(string label, Control x, Control y)
    {
        var root = new StackPanel { Spacing = 2 };
        root.Children.Add(new TextBlock { Text = label });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 }; row.Children.Add(x); row.Children.Add(y); root.Children.Add(row); return root;
    }
    private static float Parse(TextBox box) => float.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : throw new FormatException($"'{box.Text}' is not a finite number.");
    private static void SetNumber(TextBox box, float value) => box.Text = value.ToString("G9", CultureInfo.InvariantCulture);
    private static string Required(string? value, string name) => string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException($"{name} cannot be empty.") : value.Trim();

    private sealed record HierarchyRow(NodeHandle2D Node, NodeHandle2D Parent, string Label) { public override string ToString() => Label; }
    private sealed record AssetRow(string Alias, StableAssetReference2D Reference) { public override string ToString() => $"{Alias} → {Reference}"; }
}
