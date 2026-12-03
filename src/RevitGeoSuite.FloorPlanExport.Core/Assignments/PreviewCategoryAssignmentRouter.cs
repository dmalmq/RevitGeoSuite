using System;
using System.Collections.Generic;
using RevitGeoSuite.FloorPlanExport.Core.Models;

namespace RevitGeoSuite.FloorPlanExport.Core.Assignments;

/// <summary>
/// Routes preview category assignment edits to the floor and/or room assignment session
/// that actually resolves the affected features. In Hybrid mode a single preview can hold
/// both room-derived features ("room") and floor-fallback features ("floor"), so routing
/// purely by <see cref="UnitAttributeSource"/> would send floor-fallback edits to the room
/// dictionary where preview reprojection and export never read them.
/// </summary>
public static class PreviewCategoryAssignmentRouter
{
    public static void StageOverride(
        UnitAttributeSource attributeSource,
        PreviewCategoryAssignmentSession floorSession,
        PreviewCategoryAssignmentSession roomSession,
        string key,
        string category,
        IEnumerable<string?>? sourceKinds = null)
    {
        if (floorSession is null)
        {
            throw new ArgumentNullException(nameof(floorSession));
        }

        if (roomSession is null)
        {
            throw new ArgumentNullException(nameof(roomSession));
        }

        (bool targetFloor, bool targetRoom) = ResolveTargets(attributeSource, sourceKinds);
        if (targetFloor)
        {
            floorSession.StageOverride(key, category);
        }

        if (targetRoom)
        {
            roomSession.StageOverride(key, category);
        }
    }

    public static void StageClearOverride(
        UnitAttributeSource attributeSource,
        PreviewCategoryAssignmentSession floorSession,
        PreviewCategoryAssignmentSession roomSession,
        string key,
        IEnumerable<string?>? sourceKinds = null)
    {
        if (floorSession is null)
        {
            throw new ArgumentNullException(nameof(floorSession));
        }

        if (roomSession is null)
        {
            throw new ArgumentNullException(nameof(roomSession));
        }

        (bool targetFloor, bool targetRoom) = ResolveTargets(attributeSource, sourceKinds);
        if (targetFloor)
        {
            floorSession.StageClearOverride(key);
        }

        if (targetRoom)
        {
            roomSession.StageClearOverride(key);
        }
    }

    public static (bool TargetFloor, bool TargetRoom) ResolveTargets(
        UnitAttributeSource attributeSource,
        IEnumerable<string?>? sourceKinds)
    {
        bool hasFloor = false;
        bool hasRoom = false;

        if (sourceKinds != null)
        {
            foreach (string? rawKind in sourceKinds)
            {
                if (string.IsNullOrWhiteSpace(rawKind))
                {
                    continue;
                }

                string trimmed = rawKind!.Trim();
                if (string.Equals(trimmed, "floor", StringComparison.OrdinalIgnoreCase))
                {
                    hasFloor = true;
                }
                else if (string.Equals(trimmed, "room", StringComparison.OrdinalIgnoreCase))
                {
                    hasRoom = true;
                }
            }
        }

        if (hasFloor || hasRoom)
        {
            return (hasFloor, hasRoom);
        }

        return attributeSource switch
        {
            UnitAttributeSource.Rooms => (false, true),
            UnitAttributeSource.Hybrid => (true, true),
            _ => (true, false),
        };
    }
}
