using System;
using UnityEngine;

internal sealed class ExamClock
{
    private DateTimeOffset serverAnchor;
    private double localAnchor;
    private bool calibrated;

    public DateTimeOffset Now => calibrated
        ? serverAnchor.AddSeconds(Time.realtimeSinceStartupAsDouble - localAnchor)
        : DateTimeOffset.UtcNow;

    public void Calibrate(DateTimeOffset? serverTime)
    {
        if (!serverTime.HasValue) return;
        serverAnchor = serverTime.Value;
        localAnchor = Time.realtimeSinceStartupAsDouble;
        calibrated = true;
    }

    public void Reset() => calibrated = false;
}
