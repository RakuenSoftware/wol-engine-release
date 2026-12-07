using System;
using Godot;
using Wol.Engine.World;
using GDictionary = Godot.Collections.Dictionary;

/// <summary>A character drawn on screen by its game (<see cref="FieldScene.SetCharacterScreenDrawn"/>): its sprite node stays
/// hidden through visibility changes and presentation steps, its actor and visibility wish stay, and clearing the mark
/// shows the node again as the wish says; an unknown actor is refused.</summary>
public static class ScreenDrawnSpriteContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            using var white = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8); white.Fill(Colors.White);
            using var frame = ImageTexture.CreateFromImage(white);
            using var document = Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"sprite":true,"position":[0,0,0]}],"walkmeshes":[]}""").AsGodotDictionary();
            using var character = Json.ParseString("""{"schema":1,"pixel_size":0.5,"frames":{"1":{"offset":[0,0]}},"animations":{"idle.4":[{"frame":1,"ticks":1}]},"loops":{"idle.4":true}}""").AsGodotDictionary();
            if (field.LoadField(document, new()) != Error.Ok || field.SetCharacter("0", character, new GDictionary { ["1"] = frame }) != Error.Ok) throw new InvalidOperationException("Cannot prepare the screen-drawn character.");
            var sprite = field.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");
            if (field.SetCharacterScreenDrawn("9", true) != Error.DoesNotExist) throw new InvalidOperationException("An unknown actor was marked screen drawn.");
            if (field.SetCharacterVisibility("0", true) != Error.Ok || !sprite.Visible) throw new InvalidOperationException("The unmarked sprite did not show.");
            if (field.SetCharacterScreenDrawn("0", true) != Error.Ok || sprite.Visible || !field.SpriteStates["0"].Visible || !field.Actors["0"].Visible) throw new InvalidOperationException("Marking hid more or less than the sprite node.");
            field.SetCharacterVisibility("0", true); field.AdvancePresentation();
            if (sprite.Visible) throw new InvalidOperationException("A visibility change or a presentation step showed a screen-drawn sprite node.");
            if (field.SetCharacterScreenDrawn("0", false) != Error.Ok || !sprite.Visible) throw new InvalidOperationException("Clearing the mark did not show the node as its wish says.");
            field.SetCharacterVisibility("0", false); field.SetCharacterScreenDrawn("0", true); field.SetCharacterScreenDrawn("0", false);
            if (sprite.Visible) throw new InvalidOperationException("Clearing the mark showed a node its wish hides.");
            GD.Print("WOL_SCREEN_DRAWN_SPRITE_CONTRACTS_PASS hidden=1 wish_kept=1 presentation_kept=1 restored=1 refused=1");
        }
        finally { field.QueueFree(); }
    }
}
