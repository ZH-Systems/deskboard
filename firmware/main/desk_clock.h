#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <time.h>

typedef enum { DESK_EASTERN, DESK_BC, DESK_ALBERTA, DESK_CLOCK_COUNT } desk_zone_t;
typedef struct {
    struct tm local;
    const char *abbreviation;
} desk_clock_t;

// The three clocks follow Toronto, Vancouver and Calgary civil time,
// independently of the process-wide TZ used by the rest of the application.
bool desk_clock_local(time_t utc, desk_zone_t zone, desk_clock_t *out);
void desk_clock_format_12(const struct tm *local, char *out, size_t size);
