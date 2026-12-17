#include "../Native/TurnHistory.h"
#include <cstdio>
#include <cstdlib>

static void expect(double actual, double expected, const char* label) {
    // These cases use exactly representable tick durations and angles.
    if (actual != expected) {
        std::fprintf(stderr, "%s: expected %.17g, got %.17g\n", label, expected, actual);
        std::exit(EXIT_FAILURE);
    }
}

static void checkWindow() {
    double samples[5]{};
    TurnHistory history{samples, 4};
    constexpr int fps = 8;

    expect(history.record(1, 0.25f, 8, fps), 2, "partially filled window");
    expect(history.record(1, 0.25f, -4, fps), 1, "same frame revises both ticks");
    expect(history.record(2, 0.25f, -4, fps), 0, "reversal cancels the turn");
    // The window now starts halfway through the first tick, at one degree.
    expect(history.record(3, 0.0625f, 0, fps), -0.25, "fractional window start");
    expect(history.record(4, 0, 90, fps), -0.25, "paused frame");
    expect(history.record(5, 0.0625f, 0, fps), -0.5, "zero yaw ages the window");
    expect(history.record(6, 2, 32, fps), 2, "one frame longer than the ring");
    expect(history.record(6, 2, -48, fps), -1, "second write after a hitch");
    expect(history.record(7, 0.5f, 0, fps), 0, "old samples expire");
}

int main() {
    checkWindow();
    expect(deltaAngle(-180), 180, "negative half turn");
    expect(deltaAngle(180), 180, "positive half turn");
    expect(deltaAngle(721), 1, "positive wrap");
    expect(deltaAngle(-721), -1, "negative wrap");
    std::puts("PASS  C++ turn history, interpolation, ring wrap and signed angles");
}
