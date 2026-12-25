using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Timelines;

/// <summary>
///     A sub part in the <see cref="TimelineBuilder" /> system.
///     This specific builder will build framesets, these are sets of keyframe animations or sets of animation labels.
/// </summary>
/// <remarks>
///     A single node can have both labels and keyframes, however, the labels will only control children animations.
///     Animations can only be run and defined by parent nodes, it's not possible to self contain everything you need to
///     animation.
/// </remarks>
public class FrameSetBuilder
(
    TimelineBuilder parent,
    int             startFrameID,
    int             endFrameID
)
{
    private readonly List<TimelineKeyFrame> animationKeyFrames = [];
    private readonly List<TimelineKeyFrame> labelKeyFrames     = [];

    /// <summary>
    ///     Adds a prebuilt set of keyframes to this builder.
    /// </summary>
    public FrameSetBuilder AddFrame
    (
        params TimelineKeyFrame[] keyFrame
    )
    {
        foreach (var frame in keyFrame)
        {

            switch (frame.GroupType)
            {
                case AtkTimelineKeyGroupType.Label:
                    labelKeyFrames.Add(frame);
                    break;

                case AtkTimelineKeyGroupType.Float2:
                case AtkTimelineKeyGroupType.Float:
                case AtkTimelineKeyGroupType.Byte:
                case AtkTimelineKeyGroupType.NodeTint:
                case AtkTimelineKeyGroupType.UShort:
                case AtkTimelineKeyGroupType.RGB:
                case AtkTimelineKeyGroupType.Short:
                case AtkTimelineKeyGroupType.None:
                default:
                    animationKeyFrames.Add(frame);
                    break;
            }
        }

        return this;
    }

    /// <summary>
    ///     Adds an empty keyframe.
    /// </summary>
    public FrameSetBuilder AddEmptyFrame
    (
        int frameID
    )
    {
        animationKeyFrames.Add
        (
            new TimelineAnimationKeyFrame
            {
                FrameIndex = frameID,
                GroupType  = AtkTimelineKeyGroupType.None
            }
        );

        return this;
    }

    /// <summary>
    ///     Adds a keyframe with the specified properties.
    /// </summary>
    /// <param name="frameID">Frame index</param>
    /// <param name="position">Position Offset from nodes original position.</param>
    /// <param name="alpha">Transparency, range from 0 to 255, if 0 the node will not be visible.</param>
    /// <param name="addColor">RGB Color to add, range from 0 to 255</param>
    /// <param name="multiplyColor">RGB Multiply color, range from 0 to 100, 0 will make the node fully black.</param>
    /// <param name="rotation">Rotation in radians.</param>
    /// <param name="scale">Scale</param>
    /// <param name="textColor">Text Color</param>
    /// <param name="textOutlineColor">Outline Color</param>
    /// <param name="partID">PartId, this is smoothly transitioned to change which part an image node shows over time.</param>
    /// <param name="interpolation">What kind of interpolation to use.</param>
    /// <param name="rotationDegrees">Rotation in degrees.</param>
    public FrameSetBuilder AddFrame
    (
        int                       frameID,
        Vector2?                  position         = null,
        byte?                     alpha            = null,
        Vector3?                  addColor         = null,
        Vector3?                  multiplyColor    = null,
        float?                    rotation         = null,
        Vector2?                  scale            = null,
        Vector3?                  textColor        = null,
        Vector3?                  textOutlineColor = null,
        uint?                     partID           = null,
        AtkTimelineInterpolation? interpolation    = null,
        float?                    rotationDegrees  = null
    )
    {
        if (position is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    Position      = position.Value,
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        if (alpha is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    Alpha         = alpha.Value,
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        if (addColor is not null || multiplyColor is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    AddColor      = addColor      ?? new Vector3(0.0f,   0.0f,   0.0f),
                    MultiplyColor = multiplyColor ?? new Vector3(100.0f, 100.0f, 100.0f),
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        if (rotation is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    Rotation      = rotation.Value,
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        if (rotationDegrees is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    Rotation      = rotationDegrees.Value * MathF.PI / 180.0f,
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        if (scale is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    Scale         = scale.Value,
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        if (textColor is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    TextColor     = textColor.Value,
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        if (textOutlineColor is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    TextEdgeColor = textOutlineColor.Value,
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        if (partID is not null)
        {
            animationKeyFrames.Add
            (
                new TimelineAnimationKeyFrame
                {
                    FrameIndex    = frameID,
                    PartID        = partID.Value,
                    Interpolation = interpolation ?? AtkTimelineInterpolation.Linear
                }
            );
        }

        return this;
    }

    /// <summary>
    ///     Adds an animation label
    /// </summary>
    /// <remarks>
    ///     Labels define ranges of keyframes and their behavior when at the end of the range.
    /// </remarks>
    public FrameSetBuilder AddLabel
    (
        int                     frameID,
        int                     labelID,
        AtkTimelineJumpBehavior jumpBehavior,
        int                     labelTarget
    )
    {
        labelKeyFrames.Add
        (
            new TimelineLabelSetKeyFrame
            {
                FrameIndex   = frameID,
                GroupType    = AtkTimelineKeyGroupType.Label,
                JumpBehavior = jumpBehavior,
                LabelID      = labelID,
                JumpLabelID  = labelTarget
            }
        );

        return this;
    }

    /// <summary>
    ///     Adds a standardized label pair that will run to completion and stop when played.
    /// </summary>
    public FrameSetBuilder AddLabelPair
    (
        int frameStart,
        int frameStop,
        int labelID
    )
    {
        labelKeyFrames.Add
        (
            new TimelineLabelSetKeyFrame
            {
                FrameIndex   = frameStart,
                GroupType    = AtkTimelineKeyGroupType.Label,
                JumpBehavior = AtkTimelineJumpBehavior.Start,
                LabelID      = labelID
            }
        );

        labelKeyFrames.Add
        (
            new TimelineLabelSetKeyFrame
            {
                FrameIndex   = frameStop,
                GroupType    = AtkTimelineKeyGroupType.Label,
                JumpBehavior = AtkTimelineJumpBehavior.PlayOnce,
                LabelID      = 0,
                JumpLabelID  = 0
            }
        );

        return this;
    }

    /// <summary>
    ///     Begins am individual keyframe builder.
    /// </summary>
    public KeyFrameBuilder BeginFrameBuilder
    (
        int frame
    )
        => new(this, frame);

    /// <summary>
    ///     Ends this frame sets building, and populates the parents labels and keyframes.
    /// </summary>
    /// <returns></returns>
    public TimelineBuilder EndFrameSet()
    {
        if (labelKeyFrames.Count != 0)
        {
            parent.LabelSets.Add
            (
                new TimelineLabelSet
                {
                    StartFrameID = startFrameID,
                    EndFrameID   = endFrameID,
                    Labels       = labelKeyFrames
                }
            );
        }

        if (animationKeyFrames.Count != 0)
        {
            parent.Animations.Add
            (
                new TimelineAnimation
                {
                    StartFrameID = startFrameID,
                    EndFrameID   = endFrameID,
                    KeyFrames    = animationKeyFrames
                }
            );
        }

        return parent;
    }
}
