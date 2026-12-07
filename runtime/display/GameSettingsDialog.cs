// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using Wol.Engine.Audio;
using Wol.Engine.Controls;
using Wol.Engine.Install;
using Wol.Engine.Models;

namespace Wol.Engine.Display;

/// <summary>A game-defined ON/OFF option shown inside <see cref="GameSettingsDialog"/> when opened in-game.</summary>
public sealed record GameToggleOption(
    string Name,
    string Help,
    string OnLabel,
    string OnHelp,
    string OffLabel,
    string OffHelp,
    bool Initial,
    Action<bool> OnChanged);

/// <summary>Host-provided content-pack store consumed by <see cref="GameSettingsDialog"/>'s Packs tab.</summary>
public interface IContentPackStore
{
    ContentPackSet Packs { get; }
    string InstallPack(string zipPath);
    void RemovePack(string id);
    void EnablePacks(IReadOnlyList<string> ids);
}

/// <summary>
/// Shared Godot settings window: display/graphics (<see cref="GraphicsSettings"/>), character quality,
/// field lighting, master volume (<see cref="AudioSettings"/>), pad bindings (<see cref="ControlsSettings"/>),
/// content packs (<see cref="IContentPackStore"/>), and optional game-specific toggles.
/// </summary>
public partial class GameSettingsDialog : AcceptDialog
{
    private AudioSettings _audio = null!;
    private DisplaySettings _display = null!;
    private HSlider _volume = null!;
    private OptionButton _characters = null!, _lighting = null!;
    private GraphicsSettings _graphics = null!;
    private TabContainer _tabs = null!;
    private VBoxContainer _game = null!;
    private VBoxContainer _packList = null!;
    private Label _packStatus = null!;
    private Button _installPack = null!;
    private FileDialog _packFile = null!;
    private List<string>? _enabling;
    private readonly List<string> _removing = new();
    private bool _fromField;

    public int OriginalFrameRate { get; set; } = 60;
    public string GraphicsFooterNote { get; set; } = "Fullscreen uses the display's native resolution. The fields widen to fill the window; movies and pictures keep their 4:3.";
    public string VolumeFooterNote { get; set; } = "";
    public string[] ControlActions { get; set; } = new[] { "ps_up", "ps_down", "ps_left", "ps_right", "ps_circle", "ps_cross", "ps_triangle", "ps_square", "ps_l1", "ps_r1", "ps_l2", "ps_r2", "ps_r3", "ps_start", "ps_select" };
    public string[] ControlLabels { get; set; } = new[] { "Up", "Down", "Left", "Right", "○ Circle", "× Cross", "△ Triangle", "□ Square", "L1", "R1", "L2", "R2", "R3", "Start", "Select" };
    public IContentPackStore? PackStore { get; set; }

    /// <summary>The master volume slider.</summary>
    public HSlider Volume => _volume;

    /// <summary>Raised when the window closes with a changed set of packs, the content already reloaded through them.</summary>
    public event Action? PacksApplied;

    public override void _Ready()
    {
        _audio = GetNode<AudioSettings>("/root/AudioSettings");
        _display = GetNode<DisplaySettings>("/root/DisplaySettings");
        Title = "Settings";
        OkButtonText = "Close";
        Exclusive = true;

        _tabs = new TabContainer { Name = "Tabs", CustomMinimumSize = new Vector2(780, 560) };
        AddChild(_tabs);

        var scroll = new ScrollContainer { Name = "General", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _tabs.AddChild(scroll);
        var options = new VBoxContainer { Name = "Options", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        options.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(options);
        options.AddChild(new Label { Text = "Display and graphics" });
        _graphics = GD.Load<PackedScene>("res://addons/wol_engine/runtime/display/graphics_settings.tscn").Instantiate<GraphicsSettings>();
        _graphics.Name = "Graphics";
        _graphics.OriginalFrameRate = OriginalFrameRate;
        options.AddChild(_graphics);
        if (GraphicsFooterNote.Length > 0)
            options.AddChild(new Label { Text = GraphicsFooterNote, AutowrapMode = TextServer.AutowrapMode.WordSmart });

        options.AddChild(new Label { Text = "Characters" });
        _characters = new OptionButton { Name = "Characters" };
        _characters.AddItem("Original");
        _characters.AddItem("Enhanced");
        _characters.ItemSelected += value => CharacterQuality.Choose(value == 1);
        options.AddChild(_characters);
        options.AddChild(new Label
        {
            Text = "Enhanced scales the characters' textures up with a pixel-art scaler and draws them smooth, rounds their heads and shades them softly: faces, hair and armour read as lines rather than blocks. Original shows them as on the PlayStation. A render scale above 100% sharpens their outlines further.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        });

        options.AddChild(new Label { Text = "Lighting" });
        _lighting = new OptionButton { Name = "Lighting" };
        _lighting.AddItem("Original");
        _lighting.AddItem("Enhanced");
        _lighting.ItemSelected += value => FieldLighting.Choose(value == 1);
        options.AddChild(_lighting);
        options.AddChild(new Label
        {
            Text = "Enhanced makes bright things bloom (torches, burning windows, spells), draws fire and magic brighter (brighter still on an HDR display) and lets them light the characters near them when characters are Enhanced. Original lights the fields as on the PlayStation.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        });

        _game = new VBoxContainer { Name = "Game", Visible = false };
        _game.AddThemeConstantOverride("separation", 10);
        options.AddChild(_game);

        options.AddChild(new Label { Text = "Master volume" });
        _volume = new HSlider { MinValue = 0, MaxValue = 100, Step = 1, Value = _audio.Volume * 100, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _volume.ValueChanged += value => _audio.Volume = (float)value / 100f;
        options.AddChild(_volume);
        if (VolumeFooterNote.Length > 0)
            options.AddChild(new Label { Text = VolumeFooterNote, AutowrapMode = TextServer.AutowrapMode.WordSmart });

        var controlsScroll = new ScrollContainer { Name = "Controls", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _tabs.AddChild(controlsScroll);
        controlsScroll.AddChild(new ControlsSettings
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Name = "Controls",
            Actions = ControlActions,
            Labels = ControlLabels,
        });

        var packsScroll = new ScrollContainer { Name = "Packs", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _tabs.AddChild(packsScroll);
        var packs = new VBoxContainer { Name = "Packs", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        packs.AddThemeConstantOverride("separation", 10);
        packsScroll.AddChild(packs);
        packs.AddChild(new Label
        {
            Text = "Content packs (a translation, say) give game files the game reads in place of your disc's. Your installation is never changed: switch a pack off, or remove it, and the game reads your disc's files again.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        });
        _packList = new VBoxContainer { Name = "List" };
        packs.AddChild(_packList);
        _installPack = new Button { Name = "Install", Text = "Install pack…", SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin };
        packs.AddChild(_installPack);
        _packStatus = new Label { Name = "Status", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        packs.AddChild(_packStatus);
        _packFile = new FileDialog { FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem, Filters = new[] { "*.zip ; Content pack" }, UseNativeDialog = true };
        AddChild(_packFile);
        _installPack.Pressed += () => _packFile.PopupCentered(new Vector2I(900, 600));
        _packFile.FileSelected += path =>
        {
            if (PackStore == null) return;
            try { _packStatus.Text = "Installed pack: " + PackStore.InstallPack(path) + ". Switch it on to use it."; }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
            { _packStatus.Text = "The pack was not installed: " + error.Message; }
            ShowPacks();
        };

        VisibilityChanged += () =>
        {
            if (Visible) return;
            ApplyPacks();
            _display.SavePreferences();
            _audio.SavePreferences();
            CharacterQuality.Refresh();
        };
    }

    /// <summary>Opens the settings dialog, optionally showing <paramref name="gameOptions"/> when opened during play.</summary>
    public void OpenSettings(bool inField, IReadOnlyList<GameToggleOption>? gameOptions = null)
    {
        _fromField = inField;
        _enabling = null;
        _removing.Clear();
        _packStatus.Text = "";
        ShowPacks();
        foreach (var child in _game.GetChildren()) { _game.RemoveChild(child); child.QueueFree(); }
        _game.Visible = gameOptions != null && gameOptions.Count > 0;
        if (_game.Visible) ShowGameOptions(gameOptions!);
        _volume.SetValueNoSignal(_audio.Volume * 100);
        _characters.Selected = CharacterQuality.Enhanced ? 1 : 0;
        _lighting.Selected = FieldLighting.Enhanced ? 1 : 0;
        _graphics.Refresh();
        PopupCentered();
        _tabs.CurrentTab = 0;
        GetNode<Control>("Tabs/General/Options/Graphics/Fullscreen").GrabFocus();
    }

    private void ShowPacks()
    {
        foreach (var child in _packList.GetChildren()) { _packList.RemoveChild(child); child.QueueFree(); }
        if (PackStore == null) { _installPack.Disabled = true; return; }
        var packSet = PackStore.Packs;
        var enabled = _enabling ?? new List<string>(packSet.Enabled);
        foreach (var pack in packSet.Packs)
        {
            if (_removing.Contains(pack.Id)) continue;
            var row = new HBoxContainer { Name = pack.Id };
            var toggle = new CheckButton { Name = "Enabled", Text = $"{pack.Name} ({pack.Id})", ButtonPressed = enabled.Contains(pack.Id), Disabled = _fromField, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            string id = pack.Id;
            toggle.Toggled += on =>
            {
                _enabling ??= new List<string>(packSet.Enabled);
                _enabling.Remove(id);
                if (on) _enabling.Add(id);
            };
            row.AddChild(toggle);
            var remove = new Button { Name = "Remove", Text = "Remove", Disabled = _fromField };
            remove.Pressed += () =>
            {
                _removing.Add(id);
                _enabling ??= new List<string>(packSet.Enabled);
                _enabling.Remove(id);
                ShowPacks();
            };
            row.AddChild(remove);
            _packList.AddChild(row);
        }
        if (packSet.Packs.Count == _removing.Count) _packList.AddChild(new Label { Text = "No content packs installed." });
        foreach (string error in packSet.Errors) _packList.AddChild(new Label { Text = error, AutowrapMode = TextServer.AutowrapMode.WordSmart });
        if (_fromField) _packList.AddChild(new Label { Text = "Packs are switched on and off from the title screen." });
        _installPack.Disabled = _fromField;
    }

    private void ApplyPacks()
    {
        if (PackStore == null || _fromField || (_enabling == null && _removing.Count == 0)) return;
        foreach (string id in _removing) PackStore.RemovePack(id);
        if (_enabling != null && !Enumerable.SequenceEqual(_enabling, PackStore.Packs.Enabled)) PackStore.EnablePacks(_enabling);
        _enabling = null;
        _removing.Clear();
        PacksApplied?.Invoke();
    }

    private void ShowGameOptions(IReadOnlyList<GameToggleOption> options)
    {
        foreach (var opt in options)
        {
            _game.AddChild(new Label { Text = opt.Name });
            _game.AddChild(new Label { Text = opt.Help, AutowrapMode = TextServer.AutowrapMode.WordSmart });
            var choice = new OptionButton { Name = opt.Name.Replace(' ', '_') };
            choice.AddItem(opt.OnLabel);
            choice.AddItem(opt.OffLabel);
            var help = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
            void Chosen(long index)
            {
                bool on = index == 0;
                opt.OnChanged(on);
                help.Text = on ? opt.OnHelp : opt.OffHelp;
            }
            choice.Selected = opt.Initial ? 0 : 1;
            Chosen(choice.Selected);
            choice.ItemSelected += Chosen;
            _game.AddChild(choice);
            _game.AddChild(help);
        }
    }
}
