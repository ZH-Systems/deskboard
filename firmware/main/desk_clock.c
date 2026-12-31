#include "desk_clock.h"
#include <stdio.h>

static int sunday(const struct tm *utc, int nth) {
    int first_weekday = (utc->tm_wday - (utc->tm_mday - 1) % 7 + 7) % 7;
    return 1 + (7 - first_weekday) % 7 + 7 * (nth - 1);
}

static bool at_or_after(const struct tm *utc, int month, int nth, int hour) {
    if (utc->tm_mon != month) return utc->tm_mon > month;
    int day = sunday(utc, nth);
    return utc->tm_mday > day || (utc->tm_mday == day && utc->tm_hour >= hour);
}

static bool seasonal_dst(const struct tm *utc, int standard_offset) {
    // Since 2007: second Sunday of March, 2 AM standard; first Sunday
    // of November, 2 AM daylight. The comparisons are entirely in UTC.
    return at_or_after(utc, 2, 2, 2 - standard_offset) &&
           !at_or_after(utc, 10, 1, 1 - standard_offset);
}

bool desk_clock_local(time_t utc, desk_zone_t zone, desk_clock_t *out) {
    if (!out || zone < DESK_EASTERN || zone >= DESK_CLOCK_COUNT) return false;
    struct tm calendar;
    if (!gmtime_r(&utc, &calendar)) return false;
    int standard_offset = zone == DESK_EASTERN ? -5 : zone == DESK_BC ? -8 : -7;
    const int year = calendar.tm_year + 1900;
    bool dst = seasonal_dst(&calendar, standard_offset);
    int offset = standard_offset + (dst ? 1 : 0);
    const char *abbr;
    if (zone == DESK_EASTERN) {
        abbr = dst ? "EDT" : "EST";
    } else {
        // Both provinces skipped the November 1, 2026 fall-back.
        // Vancouver now uses PCT (UTC-7); Calgary uses ABT (UTC-6).
        bool permanent = year > 2026 ||
            (year == 2026 && at_or_after(&calendar, 10, 1, 1 - standard_offset));
        if (permanent) {
            offset = standard_offset + 1;
            abbr = zone == DESK_BC ? "PCT" : "ABT";
        } else {
            abbr = zone == DESK_BC ? (dst ? "PDT" : "PST") : (dst ? "MDT" : "MST");
        }
    }
    time_t shifted = utc + (time_t)offset * 3600;
    if (!gmtime_r(&shifted, &out->local)) return false;
    out->abbreviation = abbr;
    return true;
}

void desk_clock_format_12(const struct tm *local, char *out, size_t size) {
    int hour = local->tm_hour % 12;
    snprintf(out, size, "%d:%02d %s", hour ? hour : 12, local->tm_min,
             local->tm_hour < 12 ? "AM" : "PM");
}
