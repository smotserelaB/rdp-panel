using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

namespace RdpPanel
{
    class RemoteResult
    {
        public string Error;   // null = it was started
        public int Pid;
    }

    // starts a command on a PC through WMI (Win32_Process.Create) with the admin account of the session
    static class RemoteCommand
    {
        static string ReturnText(uint code)
        {
            switch (code)
            {
                case 2: return "access denied (is the admin account an administrator on that PC?)";
                case 3: return "not enough rights";
                case 8: return "unknown failure";
                case 9: return "path not found";
                case 21: return "invalid parameter";
                default: return "Windows gave error code " + code;
            }
        }

        // visibleForUser = null: runs in the background; otherwise the command starts in the session of that user (a scheduled task)
        public static RemoteResult Run(string host, string adminUser, string adminPass, string command, string visibleForUser)
        {
            var r = new RemoteResult();
            try
            {
                if (string.IsNullOrWhiteSpace(command)) { r.Error = "there is nothing to run"; return r; }
                string line;
                if (visibleForUser == null) line = "cmd.exe /c " + command;
                else
                {
                    if (string.IsNullOrWhiteSpace(visibleForUser)) { r.Error = "fill in the user name of the session first (session settings)"; return r; }
                    string tr = command.Replace("\"", "\\\"");
                    line = "cmd.exe /c schtasks /create /tn RdpPanelRun /tr \"cmd /c " + tr + "\" /sc once /st 23:59 /ru \"" + visibleForUser + "\" /it /f && schtasks /run /tn RdpPanelRun";
                }

                var opts = new ConnectionOptions { EnablePrivileges = true, Timeout = TimeSpan.FromSeconds(10) };
                string path;
                if (NetTools.IsLocal(host)) path = @"\\.\root\cimv2";
                else
                {
                    path = @"\\" + host + @"\root\cimv2";
                    opts.Username = (adminUser.Contains("\\") || adminUser.Contains("@")) ? adminUser : host + "\\" + adminUser;
                    opts.Password = adminPass;
                }
                var scope = new ManagementScope(path, opts);
                scope.Connect();
                using (var cls = new ManagementClass(scope, new ManagementPath("Win32_Process"), null))
                {
                    var p = cls.GetMethodParameters("Create");
                    p["CommandLine"] = line;
                    var res = cls.InvokeMethod("Create", p, null);
                    uint rc = Convert.ToUInt32(res["ReturnValue"]);
                    if (rc != 0) { r.Error = ReturnText(rc); return r; }
                    r.Pid = res["ProcessId"] == null ? 0 : Convert.ToInt32(res["ProcessId"]);
                }
                return r;
            }
            catch (Exception ex)
            {
                r.Error = ex.Message;
                return r;
            }
        }

        // runs a saved command (mode 0 or 1) on the PC of a session, off the screen thread
        public static Task<RemoteResult> RunOnSession(SessionConfig sc, string command, bool visible)
        {
            string host = sc.GetHost();
            string user = sc.AdminUser;
            string pass = sc.AdminPassword;
            string rdpUser = sc.User;
            if (string.IsNullOrWhiteSpace(user))
                return Task.FromResult(new RemoteResult { Error = "no admin account is set for this session (session settings)" });
            return Task.Run(() => Run(host, user, pass, command, visible ? (rdpUser ?? "") : null));
        }
    }
}
