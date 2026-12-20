using System;
using System.Collections.Generic;
using KSP.Localization;

namespace MJCodeLocalization
{
    // Russian display strings for English text that MechJeb 2.15.4.1 draws straight
    // from code instead of going through its localization file. The dictionary is
    // consulted only at the moment text is handed to Unity's IMGUI; nothing here
    // changes MechJeb data, autopilot behaviour, or non-display strings.
    internal static class DisplayText
    {
        // Russian-only operation, decided on the first drawn string so that the
        // localization system is certainly initialised by then. Until the game
        // language is known the translator is a pass-through.
        private static bool languageKnown;
        internal static bool Enabled;

        private static bool EnsureLanguage()
        {
            if (Enabled) return true;
            if (languageKnown) return false;
            try
            {
                string language = Localizer.CurrentLanguage;
                if (string.IsNullOrEmpty(language)) return false; // not initialised yet; retry later
                Enabled = language.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
                languageKnown = true;
            }
            catch
            {
                // Not initialised yet; retry on the next string.
            }
            return Enabled;
        }

        // Whole strings drawn as-is (buttons, labels, toggles, window titles).
        internal static readonly Dictionary<string, string> Exact = new Dictionary<string, string>
        {
            // Waypoint window.
            ["Add Waypoint"] = "Добавить точку",
            ["Abort Adding"] = "Отменить добавление",
            ["Reverse"] = "Обратный порядок",
            ["Clear"] = "Очистить",
            ["Remove"] = "Удалить",
            ["Top"] = "В начало",
            ["Up"] = "Вверх",
            ["Bottom"] = "В конец",
            ["Down"] = "Вниз",
            ["Routes"] = "Маршруты",
            ["Settings"] = "Настройки",
            ["Help"] = "Помощь",
            ["Waypoints"] = "Путевые точки",
            ["Delete"] = "Удалить",
            ["Save"] = "Сохранить",
            ["Load"] = "Загрузить",
            ["Add"] = "Добавить",
            ["Set"] = "Задать",

            // Maneuver planner and operations.
            ["RCS Burn"] = "Манёвр с помощью РСУ",
            ["Kill Rotation"] = "Остановить вращение",
            ["Plan insertion burn"] = "Запланировать выход на орбиту",
            ["Rendezvous"] = "Сближение",
            ["Transfer"] = "Перелёт",
            ["change eccentricity"] = "изменить эксцентриситет",

            // Ascent and PVG settings.
            ["Ascent Settings"] = "Настройки выведения",
            ["PVG Settings"] = "Настройки PVG",
            ["Reset to PVG/RO Defaults"] = "Сбросить настройки PVG/RO",
            ["Coast Before"] = "Полёт по инерции до",
            ["Coast After"] = "Полёт по инерции после",
            ["Draw Trajectory on Map"] = "Показывать траекторию на карте",
            ["Module disabling does not kill throttle"] = "Отключение модуля не сбрасывает газ",
            ["Override Warp to Plane"] = "Отменить ускорение до плоскости",
            ["Flight Path Angle"] = "Угол траектории полёта",
            [" (unguided)"] = " (неуправл.)",
            [" (optimize)"] = " (оптимиз.)",
            ["Qα limit has been clamped to between 0 and 10000 Pa-rad"] =
                "Ограничение Qα приведено к диапазону от 0 до 10000 Па·рад",

            // Toolbar button tooltips.
            ["MechJeb Execute Next Node"] = "MechJeb — выполнить следующий манёвр",
            ["MechJeb Autostage Once"] = "MechJeb — однократное отделение ступени",
            ["MechJeb Auto-warp"] = "MechJeb — авто-ускорение времени",

            // Screen messages.
            ["Maneuver burn vector not set"] = "Вектор манёвра не задан",
            ["No maneuver nodes"] = "Нет манёвровых точек",

            // Startup compatibility dialogs.
            ["Incompatible Mods Detected"] = "Обнаружены несовместимые моды",
            ["Outdated Firespitter version detected"] = "Обнаружена устаревшая версия Firespitter",
            ["You are using a version of Firespitter that does not run properly on KSP 1.8+\n" +
             "This version may prevent the game from loading properly and may create problems for other mods"] =
                "Вы используете версию Firespitter, которая работает некорректно на KSP 1.8+\n" +
                "Эта версия может помешать нормальной загрузке игры и вызвать проблемы у других модов",

            // Other windows.
            ["Automation"] = "Автоматизация",
            ["RCS Manual Pid"] = "ПИД РСУ вручную",
            ["Show Advanced Window Settings"] = "Показывать расширенные настройки окон",
            ["Update Interval"] = "Интервал обновления",
            ["Auto"] = "Авто",
            ["Yaw"] = "Рысканье",
            ["Engine"] = "Двигатель",
            ["Display Module"] = "Модуль отображения",

            // Torque sources panel (vessel state).
            ["Torque sources"] = "Источники крутящего момента",
            ["ReactionWheel"] = "Реакционные колёса",
            ["ControlSurface"] = "Рулевые поверхности",
            ["Gimbal"] = "Поворот сопла",
            ["Diff Throttle"] = "Дифференциальная тяга",
            ["Others (FAR)"] = "Прочее (FAR)",
            ["Pos"] = "Полож.",
            ["Neg"] = "Отриц.",

            // Info items whose names are written in code, not in ru.cfg.
            ["Celestial Longitude"] = "Небесная долгота",
            ["MARK"] = "Отметить",

            // Attitude controller panels.
            ["Position"] = "Положение",
            ["Velocity"] = "Скорость",
            ["Error"] = "Ошибка",
            ["Current"] = "Текущее",
            ["Desired"] = "Заданное",
            ["Mass"] = "Масса",
            ["Smooth Torque"] = "Сглаживать крутящий момент",
            ["Response Speed"] = "Скорость реакции",
            ["Maximum Stopping Time"] = "Максимальное время остановки",
            ["Minimum Flip Time"] = "Минимальное время разворота",
            ["Reset Tuning Values"] = "Сбросить настройки",
            ["Deadband"] = "Зона нечувствительности",
            ["Soften"] = "Смягчение",
            ["Applied Torque"] = "Приложенный момент",
            ["Control Torque"] = "Управляющий момент",

            // Categories of the custom window editor (InfoItem.Category names).
            ["Orbit"] = "Орбита",
            ["Surface"] = "Поверхность",
            ["Vessel"] = "Корабль",
            ["Target"] = "Цель",
            ["Recorder"] = "Запись",
            ["Thrust"] = "Тяга",
            ["Rover"] = "Вездеход",
            ["Misc"] = "Разное",

            // Direction names of the SmartASS advanced panel (Vector6.Direction).
            ["FORWARD"] = "ВПЕРЕД",
            ["BACK"] = "НАЗАД",
            ["UP"] = "ВВЕРХ",
            ["DOWN"] = "ВНИЗ",

            // Menu position button (MechJebModuleMenu.WindowSide names).
            ["LEFT"] = "СЛЕВА",
            ["RIGHT"] = "СПРАВА",
            ["TOP"] = "СВЕРХУ",
            ["BOTTOM"] = "СНИЗУ",
        };

        // Fragments that always appear at the start of a drawn string, including
        // values appended by the code ("Last Stage: 3"). A key that is drawn on
        // its own is covered too, because the whole string starts with the key.
        internal static readonly Dictionary<string, string> Prefix = new Dictionary<string, string>
        {
            // Waypoint editor rows.
            ["Lat "] = "Широта ",
            [" -  Lon "] = " -  Дол ",
            ["  Radius: "] = "  Радиус: ",
            ["- Speed: "] = "- Скорость: ",

            // Rover window.
            ["Index "] = "Индекс ",

            // Waypoint window titles composed at runtime.
            ["ROVER Waypoints"] = "Путевые точки (вездеход)",
            ["PLANE Waypoints"] = "Путевые точки (самолёт)",

            // Ascent / PVG settings boxes.
            ["Alt: "] = "Высота: ",
            ["Min ∆v: "] = "Мин. Δv: ",
            ["Last Stage: "] = "Последняя ступень: ",
            ["Early Shutoff Stage: "] = "Ступень раннего отключения: ",
            ["Unguided Stages: "] = "Неуправляемые ступени: ",
            ["Coast Stage: "] = "Ступень полёта по инерции: ",
            ["Fixed Coast Length:"] = "Фикс. время инерции:",
            ["Ullage lead time: "] = "Время улладжа: ",
            ["Spinup stage: "] = "Ступень раскрутки: ",
            ["Spinup lead time: "] = "Время раскрутки: ",
            ["Q Trigger:"] = "Порог Q:",
            ["PVG After Stage:"] = "PVG после ступени:",
            ["New eccentricity:"] = "Новый эксцентриситет:",

            // Staging delays.
            ["Delays: "] = "Задержки: ",
            ["pre: "] = "до: ",
            ["post: "] = "после: ",
        };

        // Distinctive fragments in the middle or at the end of a composed string.
        // Each rule may carry a guard substring; it applies only when the guard is
        // already present (set after an earlier rule), which keeps short generic
        // fragments such as " of " from touching unrelated text.
        internal static readonly string[][] Replace =
        {
            new[] { " - Routes for ", " — Маршруты для " },
            new[] { " - Distance: ", " — Расстояние: " },
            new[] { " - ETA: ", " — Осталось: " },
            new[] { " - Settings", " — Настройки" },
            new[] { " of ", " из ", "Индекс " },

            // Composed startup compatibility dialog: fixed sentences around the
            // version numbers and the list of mods.
            new[] { "Some installed mods may be incompatible with this version of Kerbal Space Program. " +
                    "Features may be broken or disabled. Please check for updates to the listed mods.",
                    "Некоторые установленные моды могут быть несовместимы с этой версией Kerbal Space Program. " +
                    "Возможности могут быть сломаны или отключены. Проверьте обновления перечисленных модов." },
            new[] { "\n\nThese mods are incompatible with KSP ", "\n\nЭти моды несовместимы с KSP " },
            new[] { "\n\nThese mods are incompatible with Unity ", "\n\nЭти моды несовместимы с Unity " },

            // Export confirmation screen message (the file path follows).
            new[] { "Exported as\n", "Экспортировано в\n" },

            // Warp helper sentence: "<label> <time> before <target>." — the
            // guard matches the Russian label of the same sentence only.
            new[] { " before ", " — ", "Ускорение:" },
        };

        private const int MaxPasses = 4;

        // Returns the Russian text for a drawn English string, or the original
        // reference when no rule applies. Never throws on null or empty input.
        internal static string Translate(string text)
        {
            if (string.IsNullOrEmpty(text) || !EnsureLanguage()) return text;

            string current = text;
            for (int pass = 0; pass < MaxPasses; pass++)
            {
                string next;
                if (Exact.TryGetValue(current, out next)) return next;

                next = null;
                foreach (KeyValuePair<string, string> rule in Prefix)
                {
                    if (current.StartsWith(rule.Key, StringComparison.Ordinal))
                    {
                        next = rule.Value + current.Substring(rule.Key.Length);
                        break;
                    }
                }

                if (next == null)
                {
                    foreach (string[] rule in Replace)
                    {
                        if (rule.Length > 2 && current.IndexOf(rule[2], StringComparison.Ordinal) < 0) continue;
                        int at = current.IndexOf(rule[0], StringComparison.Ordinal);
                        if (at >= 0)
                        {
                            next = current.Substring(0, at) + rule[1] + current.Substring(at + rule[0].Length);
                            break;
                        }
                    }
                }

                if (next == null || next == current) break;
                current = next;
            }

            return current;
        }
    }
}
