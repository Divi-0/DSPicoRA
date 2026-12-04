// A small test runner for the DS code's unit tests. Every test runs in its own forked process, so the static
// state of the code under test starts fresh, and a test that hangs or crashes only fails itself.
// No <stdbool.h> here: rausb.c defines its own bool and is included into a test file after this header.
#pragma once

typedef void (*UnitTestFn)(void);

void unit_register(const char* file, const char* name, UnitTestFn fn);
_Noreturn void unit_fail(const char* file, int line, const char* format, ...)
    __attribute__((format(printf, 3, 4)));

// Hooks of the simulation (simcart.c): once in the runner before the first test, and in each test's process after
// the test returned (checks that apply to every test).
void unit_beforeAll(void);
void unit_afterEach(void);

// Runs `fn` when the current test ends, passed or failed (e.g. to delete its files).
void unit_atEnd(void (*fn)(void));

#define TEST(name)                                                                                   \
    static void name(void);                                                                          \
    __attribute__((constructor)) static void name##_register(void) { unit_register(__FILE__, #name, name); } \
    static void name(void)

#define FAIL(...) unit_fail(__FILE__, __LINE__, __VA_ARGS__)

#define CHECK(condition)                                                                             \
    do                                                                                               \
    {                                                                                                \
        if (!(condition))                                                                            \
            unit_fail(__FILE__, __LINE__, "%s", #condition);                                         \
    } while (0)

// Integers of any width; both sides are compared as unsigned 64-bit values.
#define CHECK_EQ(actual, expected)                                                                   \
    do                                                                                               \
    {                                                                                                \
        unsigned long long actual_ = (unsigned long long)(actual);                                   \
        unsigned long long expected_ = (unsigned long long)(expected);                               \
        if (actual_ != expected_)                                                                    \
            unit_fail(__FILE__, __LINE__, "%s: got %llu (0x%llX), expected %llu (0x%llX)", #actual,  \
                actual_, actual_, expected_, expected_);                                             \
    } while (0)

#define CHECK_MEM(actual, expected, length)                                                          \
    do                                                                                               \
    {                                                                                                \
        const unsigned char* actual_ = (const unsigned char*)(actual);                               \
        const unsigned char* expected_ = (const unsigned char*)(expected);                           \
        for (unsigned i_ = 0; i_ < (unsigned)(length); i_++)                                         \
            if (actual_[i_] != expected_[i_])                                                        \
                unit_fail(__FILE__, __LINE__, "%s: byte %u is 0x%02X, expected 0x%02X", #actual, i_, \
                    actual_[i_], expected_[i_]);                                                     \
    } while (0)

#define CHECK_STR(actual, expected)                                                                  \
    do                                                                                               \
    {                                                                                                \
        const char* actual_ = (actual);                                                              \
        const char* expected_ = (expected);                                                          \
        if (unit_strcmp(actual_, expected_) != 0)                                                    \
            unit_fail(__FILE__, __LINE__, "%s: got \"%s\", expected \"%s\"", #actual, actual_,       \
                expected_);                                                                          \
    } while (0)

#define CHECK_CONTAINS(text, part)                                                                   \
    do                                                                                               \
    {                                                                                                \
        const char* text_ = (text);                                                                  \
        if (!unit_contains(text_, (part)))                                                           \
            unit_fail(__FILE__, __LINE__, "%s: \"%s\" doesn't contain \"%s\"", #text, text_, (part)); \
    } while (0)

int unit_strcmp(const char* a, const char* b);
int unit_contains(const char* text, const char* part);
