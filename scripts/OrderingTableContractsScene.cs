using System;
using Godot;

namespace Wol.Engine.Contracts;

/// <summary>The ordering-table contracts (<see cref="OrderingTableContracts"/>: placement, screen bound, colour depth) on their
/// own, so every renderer runs the rendered part (field_contracts runs it too, after scenes a renderer may stop at).</summary>
public partial class OrderingTableContractsScene : Node
{
    public override async void _Ready()
    {
        try
        {
            OrderingTableContracts.Run(this);
            if (DisplayServer.GetName() != "headless") await OrderingTableContracts.RunRendered(this);
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GD.Print("WOL_ORDERING_TABLE_CONTRACTS_FAIL " + error.Message); GetTree().Quit(1); }
    }
}
