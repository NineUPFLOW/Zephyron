using System.IO;
using System.Xml.Linq;
using Zephyron.Supervisor;

namespace Zephyron.Gui;

internal readonly record struct StartupState(bool Enabled, bool Repairable, string Message, bool Disabled = false);

internal static class Autostart
{
    private static readonly object Gate = new();
    private static bool Ours => string.Equals(Path.GetFileName(Environment.ProcessPath),
        "Zephyron.exe", StringComparison.OrdinalIgnoreCase);

    private static AutostartOptions Expected() => new()
    {
        ExecutablePath = Environment.ProcessPath!,
        WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath!)!,
        Arguments = TrayIcon.Switch,
        UserId = AutostartTask.CurrentUserId(),
    };

    internal static StartupState Inspect(string? xml, bool enabled, int last, AutostartOptions expected,
        Func<string, bool> exists)
    {
        if (xml is null) return new(false, false, "");
        var root = XElement.Parse(xml);
        XNamespace ns = root.Name.Namespace;
        var actions = root.Element(ns + "Actions")?.Elements().ToArray();
        var exec = actions is { Length: 1 } ? actions[0] : null;
        var trigger = root.Element(ns + "Triggers")?.Element(ns + "LogonTrigger");
        var principal = root.Element(ns + "Principals")?.Element(ns + "Principal");
        string path = ((string?)exec?.Element(ns + "Command") ?? "").Trim().Trim('"');
        var folder = (string?)exec?.Element(ns + "WorkingDirectory") ?? "";
        bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a),
            Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
        bool here = Same(path, expected.ExecutablePath);
        if (exec?.Name != ns + "Exec" || (string?)principal?.Element(ns + "UserId") != expected.UserId
            || !string.Equals(Path.GetFileName(path), "Zephyron.exe", StringComparison.OrdinalIgnoreCase))
            return new(false, false, "Задача Zephyron принадлежит другой программе или пользователю.");
        if (!here && exists(path))
            return new(false, false, "Автозапуск настроен для другой копии Zephyron.");
        if (!enabled || (bool?)root.Element(ns + "Settings")?.Element(ns + "Enabled") == false)
            return new(false, false, "Задача отключена в Windows.", Disabled: true);
        if (!exists(expected.ExecutablePath))
            return new(false, false, "Текущий файл Zephyron.exe не найден.");
        if (!here || !Same(folder, expected.WorkingDirectory)
            || (string?)exec.Element(ns + "Arguments") != expected.Arguments
            || (string?)trigger?.Element(ns + "UserId") != expected.UserId
            || (bool?)trigger?.Element(ns + "Enabled") == false
            || (string?)principal.Element(ns + "RunLevel") != "HighestAvailable")
            return new(false, true, "Задача автозапуска требует восстановления.");
        // SCHED_S_TASK_RUNNING, READY, HAS_NOT_RUN — не ошибки запуска.
        return last is 0 or 0x41300 or 0x41301 or 0x41303
            ? new(true, false, "")
            : new(true, false, $"Последний запуск завершился с кодом 0x{last:X8}. Проверьте журнал планировщика.");
    }

    private static StartupState Read(AutostartOptions expected)
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        dynamic folder = service.GetFolder(@"\");
        dynamic task;
        try { task = folder.GetTask(expected.TaskName); }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002)) { return new(false, false, ""); }
        return Inspect((string)task.Xml, (bool)task.Enabled, (int)task.LastTaskResult, expected, File.Exists);
    }

    internal static StartupState Check(bool repair = false)
    {
        if (!Ours) return new(false, false, "");
        lock (Gate)
        {
            try
            {
                var expected = Expected();
                var status = Read(expected);
                if (!repair || !status.Repairable) return status;
                var result = AutostartTask.Install(expected);
                return result.Ok ? Read(expected) : new(false, true, result.Output);
            }
            catch (Exception ex) { return new(false, false, "Планировщик: " + ex.GetBaseException().Message); }
        }
    }

    public static (bool Ok, string Output) TurnOff()
    {
        lock (Gate)
            return Ours ? AutostartTask.Remove(AutostartTask.DefaultTaskName) : (false, "не из программы");
    }

    public static (bool Ok, string Output) TurnOn()
    {
        if (!Ours) return (false, "не из программы");
        lock (Gate)
        {
            try
            {
                var expected = Expected();
                var state = Read(expected);
                if (state.Enabled) return (true, state.Message);
                if (!string.IsNullOrEmpty(state.Message) && !state.Repairable && !state.Disabled)
                    return (false, state.Message);
                var result = AutostartTask.Install(expected);
                if (!result.Ok) return result;
                var verified = Read(expected);
                return (verified.Enabled, verified.Message ?? "Задача не найдена после записи.");
            }
            catch (Exception ex) { return (false, ex.GetBaseException().Message); }
        }
    }
}
