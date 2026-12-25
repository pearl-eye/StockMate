using System.Numerics;

namespace AddonToolkit.Timelines;

/// <summary>
///     The main class used for building a custom timeline/timeline animation.
/// </summary>
public class TimelineBuilder
{
    internal List<TimelineAnimation> Animations = [];
    internal List<TimelineLabelSet>  LabelSets  = [];

    /// <summary>
    ///     The main function to start building a timeline.
    ///     Give this function the full range of frames you want to build timelines for.
    /// </summary>
    /// <remarks>
    ///     Every 60 keyframes represents a 1second animation regardless of the games actual framerate.
    /// </remarks>
    /// <param name="startFrameID">The starting frame index.</param>
    /// <param name="endFrameID">The ending frame index.</param>
    public FrameSetBuilder BeginFrameSet
    (
        int startFrameID,
        int endFrameID
    )
        => new(this, startFrameID, endFrameID);

    /// <summary>
    ///     Directly adds a full frameset with specified animation.
    /// </summary>
    public TimelineBuilder AddFrameSetWithFrame
    (
        int      startFrameID,
        int      endFrameID,
        int      frameID,
        Vector2? position         = null,
        byte?    alpha            = null,
        Vector3? addColor         = null,
        Vector3? multiplyColor    = null,
        float?   rotation         = null,
        Vector2? scale            = null,
        Vector3? textColor        = null,
        Vector3? textOutlineColor = null,
        uint?    partID           = null
    )
    {

        new FrameSetBuilder(this, startFrameID, endFrameID)
            .AddFrame(frameID, position, alpha, addColor, multiplyColor, rotation, scale, textColor, textOutlineColor, partID)
            .EndFrameSet();

        return this;
    }

    /// <summary>
    ///     Begins a frameset builder for the specified ranges, but targeting a specific frame index for building the
    ///     animation.
    /// </summary>
    public KeyFrameBuilder AddFrame
    (
        int frameSetStart,
        int frameSetEnd,
        int frameIndex
    )
        => new(new FrameSetBuilder(this, frameSetStart, frameSetEnd), frameIndex);

    /// <summary>
    ///     Constructs the actual native object that will be set in the games memory to do the animations.
    /// </summary>
    public Timeline Build()
    {
        var newTimeline = new Timeline();

        if (LabelSets.Count != 0)
        {
            newTimeline.LabelSets             = LabelSets;
            newTimeline.LabelFrameIdxDuration = LabelSets.Max(label => label.EndFrameID) - 1;
            newTimeline.LabelEndFrameIdx      = LabelSets.Max(label => label.EndFrameID);
        }

        if (Animations.Count != 0)
            newTimeline.Animations = Animations;

        return newTimeline;
    }
}
