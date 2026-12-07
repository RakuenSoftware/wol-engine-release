using System;
using Godot;

namespace Wol.Engine.Contracts;

/// <summary>The PlayStation texture addressing contracts (<see cref="AffineTextureContracts"/>) on their own, so every renderer
/// runs the rendered part.</summary>
public partial class AffineTextureContractsScene : Node
{
    public override async void _Ready()
    {
        try
        {
            AffineTextureContracts.Run(this);
            if (DisplayServer.GetName() != "headless") await AffineTextureContracts.RunRendered(this);
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GD.Print("WOL_AFFINE_TEXTURE_CONTRACTS_FAIL " + error.Message); GetTree().Quit(1); }
    }
}
