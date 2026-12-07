using System;

namespace Liquidwarp.FrameSweep;

// Sample cumulative signed yaw at the reference rate. A window's turn is the difference between its endpoints.
internal sealed class TurnHistory
{
    private readonly double[] _yawAtTick;
    private double _time, _yaw;
    private double _frameStartTime, _frameStartYaw;
    private int _frame = -1;

    internal TurnHistory(int span) => _yawAtTick = new double[span + 1];

    private int Span => _yawAtTick.Length - 1;

    internal double Average
    {
        get
        {
            double start = _time - Span;
            if (start <= 0) return _yaw / Span;
            long tick = (long)start;
            double before = _yawAtTick[tick % _yawAtTick.Length];
            double after = _yawAtTick[(tick + 1) % _yawAtTick.Length];
            double startYaw = before + (after - before) * (start - tick);
            return (_yaw - startYaw) / Span;
        }
    }

    internal void Record(int frame, float seconds, double yaw, int referenceFps)
    {
        if (frame != _frame)
        {
            _frame = frame;
            _frameStartTime = _time;
            _frameStartYaw = _yaw;
            _time += seconds * referenceFps;
        }
        if (_time == _frameStartTime) return;
        _yaw += yaw;

        // Another write in this frame revises the same samples. Even a long hitch fills at most one ring.
        double rate = (_yaw - _frameStartYaw) / (_time - _frameStartTime);
        long last = (long)_time;
        long first = Math.Max((long)_frameStartTime + 1, last - Span);
        for (long tick = first; tick <= last; tick++)
            _yawAtTick[tick % _yawAtTick.Length] = _frameStartYaw + (tick - _frameStartTime) * rate;
    }
}
