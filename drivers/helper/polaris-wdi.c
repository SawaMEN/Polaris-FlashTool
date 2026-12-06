/* SPDX-License-Identifier: LGPL-3.0-or-later */
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h> // IsUserAnAdmin; linked with shell32
#include <stdio.h>
#include <wchar.h>
#include <stdlib.h>
#include <string.h>
#include "libwdi.h"

static int result(int r, const wchar_t *stage)
{
    if (r != WDI_SUCCESS) {
        wchar_t message[512];
        swprintf(message, 512, L"%ls: libwdi error %d. See Windows setupapi.dev.log.", stage, r);
        MessageBoxW(NULL, message, L"PolarisFlashTool USB driver", MB_OK | MB_ICONERROR);
        return 20 + (r < 0 ? -r : r);
    }
    return 0;
}
static struct wdi_device_info *single_target(struct wdi_device_info *list, const char *instance)
{
    struct wdi_device_info *match = NULL, *d;
    unsigned count = 0;
    for (d = list; d != NULL; d = d->next) {
        if (d->vid != 0x2207 || d->pid != 0x330e) continue;
        count++;
        if (!d->is_composite && d->device_id && _stricmp(d->device_id, instance) == 0) match = d;
    }
    return count == 1 ? match : NULL;
}
int wmain(int argc, wchar_t **argv)
{
    if (argc == 2 && wcscmp(argv[1], L"--check") == 0) {
        for (int type = WDI_WINUSB; type <= WDI_LIBUSBK; ++type)
            if (!wdi_is_driver_supported(type, NULL)) return 11 + type;
        if (!wdi_is_file_embedded("amd64", "libusb0.sys") ||
            !wdi_is_file_embedded("amd64", "libusbK.sys") ||
            !wdi_is_file_embedded(".", "installer_x64.exe")) return 16;
        return 0;
    }
    if (argc != 4 || wcscmp(argv[1], L"--install") != 0 ||
        wcslen(argv[2]) != 1 || argv[2][0] < L'0' || argv[2][0] > L'2') return 2;
    if (!IsUserAnAdmin()) return 3;
    int type = argv[2][0] - L'0';
    const wchar_t *prefix=L"USB\\VID_2207&PID_330E\\";
    if (_wcsnicmp(argv[3], prefix, wcslen(prefix)) != 0) return 4;
    char instance[512], directory[1024];
    if (!WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, argv[3], -1, instance, sizeof(instance), NULL, NULL)) return 4;
    struct wdi_device_info *list = NULL, *target = NULL, *fresh = NULL;
    struct wdi_options_create_list options = {0};
    struct wdi_options_prepare_driver prepare = {0};
    struct wdi_options_install_driver install = {0};
    int r;
    options.list_all = TRUE;
    options.trim_whitespaces = TRUE;
    prepare.driver_type = type;
    prepare.vendor_name = "Polaris RK3308";
    install.pending_install_timeout = 120000;
    // Never install a class-wide WCID/filter or accept arbitrary external certificates.
    if (!wdi_is_driver_supported(type, NULL)) return 5;
    r = wdi_create_list(&list, &options);
    if (r != WDI_SUCCESS) return result(r, L"Enumerate USB");
    target = single_target(list, instance);
    if (!target) { wdi_destroy_list(list); return 6; }
    wchar_t temp[MAX_PATH], folder[MAX_PATH], guidText[40];
    GUID guid;
    DWORD length = GetTempPathW(MAX_PATH, temp);
    if (!length || length >= MAX_PATH || FAILED(CoCreateGuid(&guid)) ||
        !StringFromGUID2(&guid, guidText, 40) ||
        swprintf(folder, MAX_PATH, L"%lsPolarisWdi-%ls", temp, guidText) < 0 ||
        !WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, folder, -1, directory, sizeof(directory), NULL, NULL)) {
        wdi_destroy_list(list); return 7;
    }
    if (!CreateDirectoryW(folder, NULL)) { wdi_destroy_list(list); return 7; }
    r = wdi_prepare_driver(target, directory, "polaris-rk3308.inf", &prepare);
    wdi_destroy_list(list);
    if (r != WDI_SUCCESS) return result(r, L"Prepare driver package");
    r = wdi_create_list(&fresh, &options);
    if (r != WDI_SUCCESS) return result(r, L"Recheck USB");
    target = single_target(fresh, instance);
    if (!target) { wdi_destroy_list(fresh); return 8; }
    r = wdi_install_driver(target, directory, "polaris-rk3308.inf", &install);
    wdi_destroy_list(fresh);
    return result(r, L"Install USB driver");
}
