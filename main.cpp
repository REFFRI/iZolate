#include <windows.h>
#include <shellapi.h>
#include <string>

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR args, int) {
    wchar_t file[32768];
    const DWORD n = GetModuleFileNameW(nullptr, file, ARRAYSIZE(file));
    if (!n || n >= ARRAYSIZE(file)) return 1;
    const std::wstring path(file, n);
    const auto dir = path.substr(0, path.find_last_of(L'\\')) + L"\\App";
    const auto exe = dir + L"\\iZolate.exe";
    const bool check = !wcscmp(args, L"--verify-package");
    for (auto part : {L"iZolate.exe", L"iZolate.dll", L"iZolate.runtimeconfig.json",
                     L"sing-box.exe", L"Guard.exe", L"Probe.exe", L"libcronet.dll"}) {
        const auto attr = GetFileAttributesW((dir + L"\\" + part).c_str());
        if (attr == INVALID_FILE_ATTRIBUTES || (attr & FILE_ATTRIBUTE_DIRECTORY)) {
            if (!check) MessageBoxW(nullptr, L"Распакуйте архив целиком. Папка App со всеми файлами должна быть рядом с iZolate.exe.", L"iZolate", MB_ICONERROR);
            return 2;
        }
    }
    if (check) return 0;
    SHELLEXECUTEINFOW info{sizeof(info)};
    info.fMask = SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI;
    info.lpVerb = L"runas";
    info.lpFile = exe.c_str();
    info.lpDirectory = dir.c_str();
    if (!wcscmp(args, L"--just-updated") || !wcscmp(args, L"--recover") || !wcscmp(args, L"--check-network"))
        info.lpParameters = args;
    info.nShow = SW_SHOWNORMAL;
    if (ShellExecuteExW(&info)) return 0;
    if (GetLastError() != ERROR_CANCELLED)
        MessageBoxW(nullptr, L"Не удалось запустить App\\iZolate.exe. Проверьте содержимое папки и права доступа.", L"iZolate", MB_ICONERROR);
    return 3;
}
