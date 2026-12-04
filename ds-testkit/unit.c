// Test runner, see unit.h. Usage: ds-unit-tests [-v] [part of a test or file name]
#include <signal.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>
#include "unit.h"

#define MAX_TESTS       1024
#define TIMEOUT_SECONDS 20

typedef struct
{
    const char* file;
    const char* name;
    UnitTestFn fn;
    int order;
} UnitTest;

static UnitTest sTests[MAX_TESTS];
static int sTestCount;
static const UnitTest* sCurrent;
static void (*sAtEnd[8])(void);
static int sAtEndCount;

void unit_atEnd(void (*fn)(void))
{
    if (sAtEndCount < 8)
        sAtEnd[sAtEndCount++] = fn;
}

static void runAtEnd(void)
{
    while (sAtEndCount > 0)
        sAtEnd[--sAtEndCount]();
}

void unit_register(const char* file, const char* name, UnitTestFn fn)
{
    if (sTestCount == MAX_TESTS)
    {
        fprintf(stderr, "too many tests\n");
        exit(2);
    }
    const char* slash = strrchr(file, '/');
    sTests[sTestCount] = (UnitTest){ slash ? slash + 1 : file, name, fn, sTestCount };
    sTestCount++;
}

void unit_fail(const char* file, int line, const char* format, ...)
{
    const char* slash = strrchr(file, '/');
    fprintf(stderr, "FAIL %s\n     %s:%d: ", sCurrent ? sCurrent->name : "?", slash ? slash + 1 : file, line);
    va_list args;
    va_start(args, format);
    vfprintf(stderr, format, args);
    va_end(args);
    fprintf(stderr, "\n");
    fflush(stderr);
    runAtEnd();
    _exit(1);
}

int unit_strcmp(const char* a, const char* b)
{
    return strcmp(a ? a : "(null)", b ? b : "(null)");
}

int unit_contains(const char* text, const char* part)
{
    return text && part && strstr(text, part) != NULL;
}

static int compareTests(const void* a, const void* b)
{
    // by file, then in the order they are written (the constructors run in that order)
    const UnitTest* x = a;
    const UnitTest* y = b;
    int byFile = strcmp(x->file, y->file);
    return byFile != 0 ? byFile : x->order - y->order;
}

static int runOne(const UnitTest* test)
{
    fflush(stdout);
    fflush(stderr);
    pid_t pid = fork();
    if (pid < 0)
    {
        perror("fork");
        return 0;
    }
    if (pid == 0)
    {
        sCurrent = test;
        alarm(TIMEOUT_SECONDS);
        test->fn();
        unit_afterEach();
        runAtEnd();
        fflush(stdout);
        _exit(0);
    }
    int status = 0;
    waitpid(pid, &status, 0);
    if (WIFEXITED(status))
        return WEXITSTATUS(status) == 0;
    int signal = WIFSIGNALED(status) ? WTERMSIG(status) : 0;
    if (signal == SIGALRM)
        fprintf(stderr, "FAIL %s\n     timed out after %d s (endless loop?)\n", test->name, TIMEOUT_SECONDS);
    else
        fprintf(stderr, "FAIL %s\n     crashed (%s)\n", test->name, strsignal(signal));
    return 0;
}

int main(int argc, char** argv)
{
    int verbose = 0;
    const char* filter = NULL;
    for (int i = 1; i < argc; i++)
    {
        if (strcmp(argv[i], "-v") == 0)
            verbose = 1;
        else
            filter = argv[i];
    }

    qsort(sTests, sTestCount, sizeof(sTests[0]), compareTests);
    unit_beforeAll();

    int passed = 0, failed = 0;
    const char* lastFile = NULL;
    for (int i = 0; i < sTestCount; i++)
    {
        const UnitTest* test = &sTests[i];
        if (filter && !strstr(test->name, filter) && !strstr(test->file, filter))
            continue;
        if (verbose && (!lastFile || strcmp(lastFile, test->file) != 0))
            printf("%s\n", test->file);
        lastFile = test->file;
        if (runOne(test))
        {
            passed++;
            if (verbose)
                printf("  ok   %s\n", test->name);
        }
        else
            failed++;
    }
    printf("%d passed, %d failed\n", passed, failed);
    return failed == 0 && passed > 0 ? 0 : 1;
}
