#pragma once

#include <algorithm>
#include <cmath>
#include <cstdint>

struct TurnHistory {
    double* samples;
    int span;
    int frame = -1;
    double time = 0, yaw = 0, frameStartTime = 0, frameStartYaw = 0;

    double record(int currentFrame, float seconds, double delta, int fps) {
        if (frame != currentFrame) {
            frame = currentFrame;
            frameStartTime = time;
            frameStartYaw = yaw;
            time += seconds * static_cast<float>(fps);
        }
        const int64_t size = int64_t(span) + 1;
        if (time != frameStartTime) {
            yaw += delta;
            double rate = (yaw - frameStartYaw) / (time - frameStartTime);
            int64_t last = static_cast<int64_t>(time);
            // Multiple writes in the same frame revise the same reference ticks.
            int64_t first = (std::max)(static_cast<int64_t>(frameStartTime) + 1, last - span);
            for (int64_t tick = first; tick <= last; ++tick)
                samples[tick % size] = frameStartYaw + (static_cast<double>(tick) - frameStartTime) * rate;
        }
        double start = time - span;
        if (start <= 0) return yaw / span;
        int64_t tick = static_cast<int64_t>(start);
        double before = samples[tick % size], after = samples[(tick + 1) % size];
        return (yaw - (before + (after - before) * (start - static_cast<double>(tick)))) / span;
    }
};

inline float deltaAngle(float delta) {
    float angle = delta - std::floor(delta / 360.f) * 360.f;
    angle = std::fmin(360.f, std::fmax(0.f, angle));
    return angle > 180.f ? angle - 360.f : angle;
}
