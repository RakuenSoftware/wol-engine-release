namespace Wol.Engine.World;

/// <summary>
/// One of the field's native script commands. A game converts its own scripts into
/// these; the field presents them on its own clock and completes the awaited ones through the flow that issued them.
/// Frame counts and rates are in the script's own frames, <see cref="FrameRate"/> a second (0: the field's own rate),
/// rounded up to whole frames, so a converted script keeps its source's timing. Headings are radians, places and
/// distances field units. Eases name the field's script curves: 0 to 3 the base
/// shapes, 4 to 7 the curves <see cref="CameraCurveSet"/> sets.
/// </summary>
public abstract record FieldCommand
{
    /// <summary>Whether the issuing flow waits for it.</summary>
    public bool Awaited { get; init; }

    /// <summary>The script's frames a second; 0 for the field's own rate.</summary>
    public double FrameRate { get; init; }
}
