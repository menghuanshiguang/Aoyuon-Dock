// SPDX-License-Identifier: GPL-3.0-or-later
// Aoyuon-Dock injector and CLI.
use std::ffi::c_void;
use std::mem::{size_of, zeroed};
use std::path::{Path, PathBuf};
use std::ptr::{null, null_mut};

use windows_sys::Win32::Foundation::{CloseHandle, GetLastError, INVALID_HANDLE_VALUE};
use windows_sys::Win32::Security::{
    GetSidSubAuthority, GetSidSubAuthorityCount, GetTokenInformation, TokenIntegrityLevel,
    TOKEN_MANDATORY_LABEL, TOKEN_QUERY,
};
use windows_sys::Win32::System::Diagnostics::Debug::WriteProcessMemory;
use windows_sys::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, Process32FirstW, Process32NextW, PROCESSENTRY32W, TH32CS_SNAPPROCESS,
};
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows_sys::Win32::System::Memory::{
    VirtualAllocEx, VirtualFreeEx, MEM_COMMIT, MEM_RELEASE, MEM_RESERVE, PAGE_READWRITE,
};
use windows_sys::Win32::System::Threading::{
    CreateRemoteThread, OpenProcess, OpenProcessToken, WaitForSingleObject, INFINITE,
    PROCESS_CREATE_THREAD, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_VM_OPERATION, PROCESS_VM_WRITE,
};
use windows_sys::Win32::UI::Shell::{IsUserAnAdmin, ShellExecuteW};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    FindWindowW, GetShellWindow, GetWindowThreadProcessId, SW_SHOWNORMAL,
};

const APP_DIR: &str = "AoyuonDock";

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

fn base_dir() -> PathBuf {
    std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from("C:\\Windows\\Temp"))
        .join(APP_DIR)
}

fn ensure_base_dir() -> PathBuf {
    let dir = base_dir();
    let _ = std::fs::create_dir_all(&dir);
    dir
}

fn cmd_path() -> PathBuf {
    base_dir().join("cmd.txt")
}

fn config_path() -> PathBuf {
    base_dir().join("config.ini")
}

fn broker_cmd_path() -> PathBuf {
    base_dir().join("broker_cmd.txt")
}

fn broker_log_path() -> PathBuf {
    base_dir().join("broker.log")
}

fn payload_log_path() -> PathBuf {
    base_dir().join("payload.log")
}

fn default_payload() -> PathBuf {
    let installed = base_dir().join("aoyuon_payload.dll");
    if installed.is_file() {
        return installed;
    }
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            let beside = dir.join("aoyuon_payload.dll");
            if beside.is_file() {
                return beside;
            }
            let nested = dir.join("payload").join("aoyuon_payload.dll");
            if nested.is_file() {
                return nested;
            }
        }
    }
    installed
}

fn write_config_if_missing() {
    let path = config_path();
    if path.is_file() {
        return;
    }
    let _ = std::fs::write(
        path,
        "appTint=0.68\ntrayTint=0.55\ntint=0.55\nfallback=0\nradius=20\nheight=40\nsource=0\n",
    );
}

fn write_cmd(cmd: &str) -> Result<(), String> {
    std::fs::write(cmd_path(), cmd).map_err(|e| format!("write {}: {e}", cmd_path().display()))
}

fn tail_lines(path: &Path, count: usize) -> String {
    let text = std::fs::read_to_string(path).unwrap_or_default();
    let lines: Vec<&str> = text.lines().collect();
    let start = lines.len().saturating_sub(count);
    lines[start..].join("\n")
}

fn integrity_of(pid: u32) -> Option<u32> {
    unsafe {
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if process.is_null() {
            return None;
        }
        let mut token = null_mut();
        if OpenProcessToken(process, TOKEN_QUERY, &mut token) == 0 {
            CloseHandle(process);
            return None;
        }
        let mut len = 0u32;
        GetTokenInformation(token, TokenIntegrityLevel, null_mut(), 0, &mut len);
        if len == 0 {
            CloseHandle(token);
            CloseHandle(process);
            return None;
        }
        let mut buf = vec![0u8; len as usize];
        let ok = GetTokenInformation(
            token,
            TokenIntegrityLevel,
            buf.as_mut_ptr() as *mut c_void,
            len,
            &mut len,
        );
        let mut rid = None;
        if ok != 0 {
            let label = &*(buf.as_ptr() as *const TOKEN_MANDATORY_LABEL);
            let sid = label.Label.Sid;
            let count = *GetSidSubAuthorityCount(sid);
            if count > 0 {
                rid = Some(*GetSidSubAuthority(sid, (count - 1) as u32));
            }
        }
        CloseHandle(token);
        CloseHandle(process);
        rid
    }
}

fn pid_of_window(hwnd: *mut c_void) -> Option<u32> {
    if hwnd.is_null() {
        return None;
    }
    let mut pid = 0u32;
    unsafe {
        GetWindowThreadProcessId(hwnd, &mut pid);
    }
    (pid != 0).then_some(pid)
}

fn find_explorer() -> Option<u32> {
    // GetShellWindow gives the desktop window owned by explorer; the taskbar
    // is a second reliable handle. Process enumeration is the last resort.
    unsafe {
        if let Some(pid) = pid_of_window(GetShellWindow()) {
            return Some(pid);
        }
        let class = wide("Shell_TrayWnd");
        if let Some(pid) = pid_of_window(FindWindowW(class.as_ptr(), null())) {
            return Some(pid);
        }

        let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snap == INVALID_HANDLE_VALUE {
            eprintln!("CreateToolhelp32Snapshot failed: {}", GetLastError());
            return None;
        }
        let mut entry: PROCESSENTRY32W = zeroed();
        entry.dwSize = size_of::<PROCESSENTRY32W>() as u32;
        let mut found = None;
        if Process32FirstW(snap, &mut entry) != 0 {
            loop {
                let end = entry
                    .szExeFile
                    .iter()
                    .position(|&c| c == 0)
                    .unwrap_or(entry.szExeFile.len());
                let name = String::from_utf16_lossy(&entry.szExeFile[..end]);
                if name.eq_ignore_ascii_case("explorer.exe") {
                    found = Some(entry.th32ProcessID);
                    break;
                }
                if Process32NextW(snap, &mut entry) == 0 {
                    break;
                }
            }
        }
        CloseHandle(snap);
        found
    }
}

fn inject(pid: u32, dll: &str) -> Result<(), String> {
    let path = wide(dll);
    let path_bytes = path.len() * 2;
    unsafe {
        let process = OpenProcess(
            PROCESS_CREATE_THREAD | PROCESS_VM_OPERATION | PROCESS_VM_WRITE,
            0,
            pid,
        );
        if process.is_null() {
            let err = GetLastError();
            let query = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
            let query_ok = !query.is_null();
            let query_err = if query_ok { 0 } else { GetLastError() };
            if query_ok {
                CloseHandle(query);
            }
            return Err(format!(
                "OpenProcess failed: {err} (query-limited: {query_ok}, err {query_err})"
            ));
        }

        let remote = VirtualAllocEx(
            process,
            null(),
            path_bytes,
            MEM_COMMIT | MEM_RESERVE,
            PAGE_READWRITE,
        );
        if remote.is_null() {
            let err = GetLastError();
            CloseHandle(process);
            return Err(format!("VirtualAllocEx failed: {}", err));
        }

        let mut written = 0usize;
        if WriteProcessMemory(
            process,
            remote,
            path.as_ptr() as *const c_void,
            path_bytes,
            &mut written,
        ) == 0
        {
            let err = GetLastError();
            VirtualFreeEx(process, remote, 0, MEM_RELEASE);
            CloseHandle(process);
            return Err(format!("WriteProcessMemory failed: {}", err));
        }

        let kernel32 = GetModuleHandleW(wide("kernel32.dll").as_ptr());
        let load_library = GetProcAddress(kernel32, b"LoadLibraryW\0".as_ptr());
        let Some(load_library) = load_library else {
            VirtualFreeEx(process, remote, 0, MEM_RELEASE);
            CloseHandle(process);
            return Err("GetProcAddress(LoadLibraryW) failed".into());
        };
        let start: unsafe extern "system" fn(*mut c_void) -> u32 =
            std::mem::transmute(load_library);

        let thread = CreateRemoteThread(process, null(), 0, Some(start), remote, 0, null_mut());
        if thread.is_null() {
            let err = GetLastError();
            VirtualFreeEx(process, remote, 0, MEM_RELEASE);
            CloseHandle(process);
            return Err(format!("CreateRemoteThread failed: {}", err));
        }

        WaitForSingleObject(thread, INFINITE);
        CloseHandle(thread);
        VirtualFreeEx(process, remote, 0, MEM_RELEASE);
        CloseHandle(process);
        Ok(())
    }
}

/// Returns true when a new elevated copy was started and this process
/// should exit. Returns false when already elevated.
fn relaunch_elevated() -> bool {
    unsafe {
        if IsUserAnAdmin() != 0 {
            return false;
        }
        let exe = match std::env::current_exe() {
            Ok(p) => p,
            Err(e) => {
                eprintln!("current_exe failed: {e}");
                return false;
            }
        };
        let args: Vec<String> = std::env::args().skip(1).collect();
        let quoted: Vec<String> = args
            .iter()
            .map(|a| {
                if a.contains(' ') || a.contains('\t') {
                    format!("\"{a}\"")
                } else {
                    a.clone()
                }
            })
            .collect();
        let params = quoted.join(" ");
        let op = wide("runas");
        let file = wide(&exe.to_string_lossy());
        let params_w = wide(&params);
        let result = ShellExecuteW(
            null_mut(),
            op.as_ptr(),
            file.as_ptr(),
            params_w.as_ptr(),
            null(),
            SW_SHOWNORMAL,
        );
        let code = result as isize;
        if code > 32 {
            eprintln!("elevation requested; continuing in the elevated process");
            true
        } else {
            eprintln!("elevation failed (ShellExecuteW={code}); run AoyuonDock as administrator");
            false
        }
    }
}

fn broker_log(msg: &str) {
    use std::io::Write;
    if let Ok(mut f) = std::fs::OpenOptions::new()
        .create(true)
        .append(true)
        .open(broker_log_path())
    {
        let _ = writeln!(f, "{msg}");
    }
}

fn run_broker() {
    broker_log(&format!("broker started pid={}", std::process::id()));
    let cmd_path = broker_cmd_path();
    let mut last = String::new();
    loop {
        let cmd = std::fs::read_to_string(&cmd_path).unwrap_or_default();
        let cmd = cmd.trim().to_string();
        if !cmd.is_empty() && cmd != last {
            last = cmd.clone();
            broker_log(&format!("command={cmd}"));
            if cmd == "exit" {
                broker_log("broker exit");
                return;
            }
            if cmd == "dock" || cmd == "restore" {
                match write_cmd(&cmd) {
                    Ok(()) => broker_log(&format!("forwarded {cmd}")),
                    Err(e) => broker_log(&format!("forward failed: {e}")),
                }
            } else if let Some(dll) = cmd.strip_prefix("inject ") {
                let dll = dll.trim();
                match find_explorer() {
                    Some(pid) => match inject(pid, dll) {
                        Ok(()) => broker_log(&format!("injected pid={pid} dll={dll}")),
                        Err(e) => broker_log(&format!("inject failed pid={pid} dll={dll}: {e}")),
                    },
                    None => broker_log("inject failed: explorer.exe not found"),
                }
            }
        }
        std::thread::sleep(std::time::Duration::from_millis(500));
    }
}

fn usage() {
    eprintln!(
        r#"Aoyuon-Dock {}
iOS-style liquid-glass dock for the Windows 11 taskbar.

Usage:
  AoyuonDock.exe --dock        Inject the payload and apply the dock.
  AoyuonDock.exe --restore     Restore the native taskbar.
  AoyuonDock.exe --broker      Stay elevated and accept commands from
                               %LOCALAPPDATA%\AoyuonDock\broker_cmd.txt
  AoyuonDock.exe --dll <path>  Use a specific payload DLL.

Payload: %LOCALAPPDATA%\AoyuonDock\aoyuon_payload.dll
Config:  %LOCALAPPDATA%\AoyuonDock\config.ini
Log:     %LOCALAPPDATA%\AoyuonDock\payload.log"#,
        env!("CARGO_PKG_VERSION")
    );
}

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let mut mode = "dock";
    let mut dll: Option<String> = None;
    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--broker" => mode = "broker",
            "--dock" => mode = "dock",
            "--restore" => mode = "restore",
            "--dll" => {
                i += 1;
                match args.get(i) {
                    Some(v) => dll = Some(v.clone()),
                    None => {
                        eprintln!("--dll requires a path");
                        std::process::exit(2);
                    }
                }
            }
            "-h" | "--help" => {
                usage();
                return;
            }
            other => {
                eprintln!("unknown argument: {other}");
                usage();
                std::process::exit(2);
            }
        }
        i += 1;
    }

    ensure_base_dir();
    write_config_if_missing();

    if relaunch_elevated() {
        return;
    }

    if mode == "broker" {
        run_broker();
        return;
    }

    let dll = dll.unwrap_or_else(|| default_payload().to_string_lossy().to_string());
    if !Path::new(&dll).is_file() {
        eprintln!("payload not found: {dll}");
        eprintln!("place aoyuon_payload.dll next to AoyuonDock.exe or in %LOCALAPPDATA%\\AoyuonDock");
        std::process::exit(1);
    }

    let pid = match find_explorer() {
        Some(pid) => pid,
        None => {
            eprintln!("explorer.exe not found");
            std::process::exit(1);
        }
    };
    println!("explorer.exe pid={pid} integrity={:X?}", integrity_of(pid));

    if let Err(e) = inject(pid, &dll) {
        eprintln!("inject failed: {e}");
        eprintln!("run as administrator if explorer.exe is at high integrity");
        std::process::exit(1);
    }
    println!("injected {dll}");

    // The TAP attaches on its own thread after LoadLibraryW returns.
    std::thread::sleep(std::time::Duration::from_millis(1800));

    let result = write_cmd(mode);
    if let Err(e) = result {
        eprintln!("{e}");
        std::process::exit(1);
    }
    std::thread::sleep(std::time::Duration::from_millis(900));

    println!("Aoyuon-Dock: {mode} dispatched");
    println!("payload log: {}", payload_log_path().display());
    let tail = tail_lines(&payload_log_path(), 16);
    if !tail.is_empty() {
        println!("{tail}");
    }
}
