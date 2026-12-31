#define _POSIX_C_SOURCE 200809L
#include "desk_clock.h"
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

// UTC timestamps are generated with mktime only in this host test. The firmware
// uses gmtime_r exclusively and does not alter global TZ for any world clock.
static time_t utc(int y,int m,int d,int h,int minute) {
    struct tm t={.tm_year=y-1900,.tm_mon=m-1,.tm_mday=d,.tm_hour=h,.tm_min=minute};
    return mktime(&t);
}
static void expect(time_t ts, desk_zone_t zone, int day, const char *abbr, const char *expected) {
    desk_clock_t value;
    char text[32];
    assert(desk_clock_local(ts,zone,&value));
    desk_clock_format_12(&value.local,text,sizeof(text));
    assert(value.local.tm_mday==day);
    assert(!strcmp(value.abbreviation,abbr));
    assert(!strcmp(text,expected));
}
int main(void) {
    setenv("TZ","UTC0",1);tzset();
    expect(utc(2026,12,31,17,0),DESK_EASTERN,31,"EST","12:00 PM");
    expect(utc(2026,12,31,17,0),DESK_BC,31,"PCT","10:00 AM");
    expect(utc(2026,12,31,17,0),DESK_ALBERTA,31,"ABT","11:00 AM");
    expect(utc(2027,7,1,16,0),DESK_EASTERN,1,"EDT","12:00 PM");
    expect(utc(2027,7,1,16,0),DESK_BC,1,"PCT","9:00 AM");
    expect(utc(2027,7,1,16,0),DESK_ALBERTA,1,"ABT","10:00 AM");
    expect(utc(2026,3,8,6,59),DESK_EASTERN,8,"EST","1:59 AM");
    expect(utc(2026,3,8,7,0),DESK_EASTERN,8,"EDT","3:00 AM");
    expect(utc(2026,11,1,5,59),DESK_EASTERN,1,"EDT","1:59 AM");
    expect(utc(2026,11,1,6,0),DESK_EASTERN,1,"EST","1:00 AM");
    expect(utc(2026,11,1,7,59),DESK_ALBERTA,1,"MDT","1:59 AM");
    expect(utc(2026,11,1,8,0),DESK_ALBERTA,1,"ABT","2:00 AM");
    expect(utc(2026,11,1,8,59),DESK_BC,1,"PDT","1:59 AM");
    expect(utc(2026,11,1,9,0),DESK_BC,1,"PCT","2:00 AM");
    expect(utc(2027,1,1,5,0),DESK_EASTERN,1,"EST","12:00 AM");
    expect(utc(2027,1,1,5,0),DESK_BC,31,"PCT","10:00 PM");
    expect(utc(2027,1,1,5,0),DESK_ALBERTA,31,"ABT","11:00 PM");
    expect(utc(2025,12,31,17,0),DESK_BC,31,"PST","9:00 AM");
    expect(utc(2025,12,31,17,0),DESK_ALBERTA,31,"MST","10:00 AM");
    // Changing the process TZ must not affect any of the world clocks.
    time_t ts=utc(2027,1,1,5,0);
    setenv("TZ","EST5EDT,M3.2.0,M11.1.0",1);tzset();
    expect(ts,DESK_BC,31,"PCT","10:00 PM");
    puts("Clock format, DST transitions, permanent time and date rollover passed");
}
