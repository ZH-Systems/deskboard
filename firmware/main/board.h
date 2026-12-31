#pragma once
#include <stdbool.h>
#include "esp_err.h"
esp_err_t board_init(void);
esp_err_t board_backlight(bool enabled);
bool board_touch_active(void);
