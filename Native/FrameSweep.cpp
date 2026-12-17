#include <windows.h>
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <utility>

#define EXPORT extern "C" __declspec(dllexport)

struct Vec2 { float x, y; };
struct Vec3 { float x, y, z; };

template<class T>
static T& field(void* instance, unsigned offset) {
    return *reinterpret_cast<T*>(static_cast<char*>(instance) + offset);
}

struct Mouse {
    void* context;
    int frame;
    float frameAllowance;
    int sprint, aiming;
};


// Bit values match Native48982.Fix in the loader.
enum Fix { SprintTurning = 2, AdsTurning = 4, AdsOverswing = 8 };
struct SharedInputs {
    uintptr_t stackLow, stackHigh;
    void* stock;
    double average;
    volatile int enabledFixes, fps;
};
struct Bindings {
    Vec3* (*stockClamp)(Vec3*, void*, Vec3*, void*);
    float (*gain)(void*, void*);
    void (*setRotation)(void*, Vec2, void*);
    void (*processSpring)(void*, float, void*);
    bool (*assignable)(void*, void*);
    void* sprintClass;
    void* transitionClass;
    void* firearmClass;
    void (*getStaticField)(void*, void*);
    void* worldField;
    bool (*cameraIsAiming)(void*, void*);
    void* firstPerson;
    void* mounting;
    void* stationary;
    void (*addValue)(void*, double, void*);
    int (*frameCount)();
    float (*deltaTime)();
    double (*fixedTime)();
    double (*renderTime)();
    SharedInputs* inputs;
    double* (*bindHistory)(void*, int);
};

// FrameSweep_Initialize_v5 receives NativeApi.Bindings and Native48982.Inputs on x64.
static_assert(sizeof(Bindings) == 168 && offsetof(Bindings, cameraIsAiming) == 80);
static_assert(offsetof(Bindings, inputs) == 152 && offsetof(Bindings, bindHistory) == 160);
static_assert(sizeof(SharedInputs) == 40 && offsetof(SharedInputs, average) == 24);
static_assert(offsetof(SharedInputs, enabledFixes) == 32 && offsetof(SharedInputs, fps) == 36);

static Bindings game;
static DWORD gameThread;
static thread_local Mouse* mouse;
static thread_local void* relativeContext;
static void* budgetOwner;
static int budgetFrame = -1;
static float remaining;

EXPORT void FrameSweep_Initialize_v5(const Bindings* bindings) {
    game = *bindings;
    gameThread = GetCurrentThreadId();
    GetCurrentThreadStackLimits(&game.inputs->stackLow, &game.inputs->stackHigh);
}

// Called in place of the virtual Player.Rotate call in TranslateAxes.
// Preserve the original vtable target and its MethodInfo, including on subclasses.
EXPORT void MouseRotate(void* player, Vec2 delta, bool ignore, void* klass) {
    auto rotate = field<void (*)(void*, Vec2, bool, void*)>(klass, 0x5C8);
    auto method = field<void*>(klass, 0x5D0);
    if (GetCurrentThreadId() != gameThread) {
        rotate(player, delta, ignore, method);
        return;
    }
    Mouse input{};
    int fixes = game.inputs->enabledFixes;
    if ((fixes & (SprintTurning | AdsTurning)) && field<bool>(player, 0xCA1)) {
        input.sprint = fixes & SprintTurning;
        if (fixes & AdsTurning) {
            // These are the virtual HandsController and IsAiming getters used by Player.
            auto hands = field<void* (*)(void*, void*)>(klass, 0xB78)(player, field<void*>(klass, 0xB80));
            if (hands && field<void*>(hands, 0x10)) {
                auto handsClass = field<void*>(hands, 0);
                if (game.assignable(game.firearmClass, handsClass))
                    input.aiming = field<bool (*)(void*, void*)>(handsClass, 0x6C8)(hands, field<void*>(handsClass, 0x6D0));
            }
        }
        if (input.sprint || input.aiming) {
            input.context = field<void*>(player, 0x60);
            input.frame = game.frameCount();
            input.frameAllowance = game.inputs->fps * game.deltaTime();
        }
    }
    Mouse* previous = std::exchange(mouse, &input);
    __try { rotate(player, delta, ignore, method); }
    __finally { mouse = previous; }
}

// Windows x64 IL2CPP passes the Vector3 result buffer before 'this'.
// Only the four stock Rotate callers below use this replacement.
static Vec3* ClampTurn(Vec3* result, void* state, Vec3* delta, void* method, float* refund) {
    Mouse* input = mouse;
    if (!input || !input->context || input->context != field<void*>(state, 0x48))
        return game.stockClamp(result, state, delta, method);
    void* klass = field<void*>(state, 0);
    float cap = field<float>(state, 0x40);
    if (cap <= 0 || !(input->aiming || (input->sprint &&
        (game.assignable(game.sprintClass, klass) || game.assignable(game.transitionClass, klass)))))
        return game.stockClamp(result, state, delta, method);

    if (budgetOwner != input->context || budgetFrame != input->frame) {
        budgetOwner = input->context;
        budgetFrame = input->frame;
        remaining = input->frameAllowance;
    }
    float gain = game.gain(field<void*>(input->context, 0x40), nullptr);
    float sensitivity = field<float>(state, 0x30);
    Vec3 turn{delta->x * gain * sensitivity, delta->y * gain * sensitivity, 0};
    float length = std::sqrt(turn.x * turn.x + turn.y * turn.y);
    float limit = cap * remaining;
    if (length > limit) {
        float scale = limit / length;
        turn.x *= scale;
        turn.y *= scale;
    }
    *result = turn;
    float used = std::sqrt(turn.x * turn.x + turn.y * turn.y);
    remaining = std::fmax(0.f, remaining - used / cap);
    if (refund) *refund = (used - std::fabs(turn.y)) / cap;
    return result;
}

EXPORT Vec3* Clamp(Vec3* result, void* state, Vec3* delta, void* method) {
    return ClampTurn(result, state, delta, method, nullptr);
}

EXPORT void ClampCollidable(void* state, Vec2* delta, bool ignore, float* refund) {
    *refund = 0;
    if (ignore) return;
    Vec3 input{delta->x, delta->y, 0}, result;
    ClampTurn(&result, state, &input, nullptr, refund);
    *delta = {result.x, result.y};
}

EXPORT void SetRelative(void* context, Vec2 value, void* method) {
    void* previous = std::exchange(relativeContext, context);
    __try { game.setRotation(context, value, method); }
    __finally { relativeContext = previous; }
}

EXPORT void SetCollidableRelative(void* context, Vec2 value, float refund, float appliedYaw) {
    if (appliedYaw == 0 && mouse && budgetOwner == context && mouse->context == context && budgetFrame == mouse->frame)
        remaining += refund;
    SetRelative(context, value, nullptr);
}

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
            time += seconds * fps;
        }
        const int64_t size = int64_t(span) + 1;
        if (time != frameStartTime) {
            yaw += delta;
            double rate = (yaw - frameStartYaw) / (time - frameStartTime);
            int64_t last = static_cast<int64_t>(time);
            // Multiple writes in the same frame revise the same reference ticks.
            int64_t first = (std::max)(static_cast<int64_t>(frameStartTime) + 1, last - span);
            for (int64_t tick = first; tick <= last; ++tick)
                samples[tick % size] = frameStartYaw + (tick - frameStartTime) * rate;
        }
        double start = time - span;
        if (start <= 0) return yaw / span;
        int64_t tick = static_cast<int64_t>(start);
        double before = samples[tick % size], after = samples[(tick + 1) % size];
        return (yaw - (before + (after - before) * (start - tick))) / span;
    }
};
static TurnHistory history{};

static float deltaAngle(float delta) {
    float angle = delta - std::floor(delta / 360.f) * 360.f;
    angle = std::fmin(360.f, std::fmax(0.f, angle));
    return angle > 180.f ? angle - 360.f : angle;
}

struct YawAngles { float previous, requested; };
EXPORT void RecordYaw(void* stock, double delta, void* context, YawAngles angles) {
    game.addValue(stock, delta, nullptr);
    if (GetCurrentThreadId() != gameThread) return;
    auto& output = *game.inputs;
    int fps = output.fps;
    if (fps <= 0) return;
    if (stock != output.stock) {
        int span = field<int>(stock, 0x10);
        double* ring = span > 0 ? game.bindHistory(stock, span) : nullptr;
        output.stock = ring ? stock : nullptr;
        if (!ring) return;
        history = {ring, span};
    }
    Vec2 limits = field<Vec2>(context, 0x14C);
    if (limits.y - limits.x < 360.f) {
        if (delta != 0) {
            float middle = (limits.x + limits.y) * 0.5f;
            delta = deltaAngle(angles.previous + float(delta) - middle) - deltaAngle(angles.previous - middle);
        }
    } else if (relativeContext != context) {
        delta = deltaAngle(float(delta));
    } else if (angles.requested > 360.f) {
        delta += 360;
    } else if (angles.requested < -360.f) {
        delta -= 360;
    }
    output.average = history.record(game.frameCount(), game.deltaTime(), delta, fps);
}

struct Timing {
    double start, end;
    float entry, initial, speed;
    int fps;

    bool outsideFade() const {
        return float(end) < entry || (speed >= 0 && (float(start) - entry) * speed >= initial);
    }
};

// Fixed and render calls consume the same samples at the rate chosen on entry.
struct AdsCursor {
    void* blend;
    void* spring;
    float entryTime;
    int entryFps, nextSample;

    void restart(void* currentBlend) {
        blend = currentBlend;
        spring = nullptr;
    }

    void begin(void* currentSpring, const Timing& time) {
        if (spring == currentSpring && entryTime == time.entry) return;
        spring = currentSpring;
        entryTime = time.entry;
        entryFps = time.fps;
        nextSample = 0;
    }
};
static AdsCursor ads{};

// IsAiming resets this blend through its virtual Value setter. Two resets can
// have identical Unity timestamps, even with no intervening fixed or render call.
EXPORT void RestartSwayBlend(void* blend, float value, void* klass) {
    if (GetCurrentThreadId() == gameThread && blend == ads.blend) ads.restart(blend);
    auto setValue = field<void (*)(void*, float, void*)>(klass, 0x1A8);
    setValue(blend, value, field<void*>(klass, 0x1B0));
}

EXPORT void ApplySamples(void* camera, void* spring, const Timing* time, bool render) {
    ads.begin(spring, *time);
    float start = static_cast<float>(time->start);
    float end = static_cast<float>(time->end);
    if (time->outsideFade()) return;
    double step = 1.f / ads.entryFps;
    int first = static_cast<int>(std::floor((time->start - ads.entryTime) / step));
    if (first > ads.nextSample) ads.nextSample = first;
    float weight = 0;
    for (;; ++ads.nextSample) {
        float due = static_cast<float>(ads.entryTime + ads.nextSample * step);
        if (due > end || (!render && due == end)) break;
        if (due >= start)
            weight += std::fmin(1.f, std::fmax(0.f, time->initial - float(ads.nextSample) / ads.entryFps * time->speed));
    }
    const auto& direction = field<Vec3>(camera, 0x300);
    auto& velocity = field<Vec3>(spring, 0x1C);
    velocity.x += direction.x * weight;
    velocity.y += direction.y * weight;
    velocity.z += direction.z * weight;
}

// Render passes its stock blend weight. Fixed loops pass their step duration and
// the number of ticks through the last tick, whose timestamp is Unity fixed time.
EXPORT bool SampleAds(void* camera, void* spring, int ticksLeft, float stepOrBlend) {
    if (!(game.inputs->enabledFixes & AdsOverswing) || GetCurrentThreadId() != gameThread) return false;
    // Both render callers have already checked strength, aiming and blindfire.
    if (ticksLeft > 0 && (!field<bool>(camera, 0x175) || field<float>(camera, 0x2FC) <= 0.f)) return false;
    void* blend = field<void*>(camera, 0x310);
    if (!blend) return false;
    double fixed = game.fixedTime();
    Timing timing{};
    timing.entry = field<float>(blend, 0x14);
    timing.initial = field<float>(blend, 0x18);
    timing.speed = field<float>(blend, 0x1C);
    timing.fps = game.inputs->fps;
    if (ticksLeft > 0) {
        timing.end = fixed - (ticksLeft - 1) * double(stepOrBlend);
        timing.start = timing.end - stepOrBlend;
    } else {
        timing.start = fixed;
        timing.end = game.renderTime();
    }
    // Falling through to stock is safe for an empty render interval only when
    // EFT would skip its impulse too. Otherwise let the local cursor suppress it.
    if ((ticksLeft > 0 || !(stepOrBlend > 0)) && timing.outsideFade()) return false;

    // Resolve the live Singleton<GameWorld> field on every active call. Unity
    // components can retain an IL2CPP object after their native object is destroyed.
    void* world = nullptr;
    game.getStaticField(game.worldField, &world);
    if (!world || !field<void*>(world, 0x10)) return false;
    void* player = field<void*>(world, 0x230);
    if (!player || !field<void*>(player, 0x10) || field<void*>(player, 0x3C0) != camera ||
        !field<void*>(camera, 0x10) || field<int>(camera, 0x1A0) != 0) return false;
    if (ticksLeft > 0 && (!field<void*>(camera, 0x3B8) || !game.cameraIsAiming(camera, nullptr))) return false;
    void* strategy = field<void*>(camera, 0x488);
    if (!strategy) return false;
    void* klass = field<void*>(strategy, 0);
    if (klass != game.firstPerson && klass != game.mounting && klass != game.stationary) return false;
    if (ads.blend != blend) ads.restart(blend);
    ApplySamples(camera, spring, &timing, ticksLeft == 0);
    return true;
}

EXPORT void SpringTick(void* spring, float dt, void* camera, int ticksLeft) {
    SampleAds(camera, spring, ticksLeft, dt);
    // Each of these direct calls passes a null IL2CPP MethodInfo.
    game.processSpring(spring, dt, nullptr);
}
