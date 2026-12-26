namespace ApexTrace.App;

public static partial class LocalizationManager
{
    private static readonly Dictionary<string, (string English, string German)> GarageLabels = new(StringComparer.Ordinal)
    {
        ["可调项"] = ("Garage", "Garage"),
        ["进站分段"] = ("Pit history", "Boxenstopps"),
        ["暂无可分段的驾驶记录。需要连续的玩家计分和进站状态。"] =
            ("No runs available. Continuous player scoring and pit status are required.",
             "Keine Abschnitte verfügbar. Fortlaufende Zeitnahme und Boxenstatus sind erforderlich."),
        ["连续驾驶 · 本机时间"] = ("Track runs · Local time", "Abschnitte · Ortszeit"),
        ["本段有效圈"] = ("Valid laps in this run", "Gültige Runden im Abschnitt"),
        ["剩余胎量 % · 左前 / 右前 / 左后 / 右后"] = ("Tyre life % · FL / FR / RL / RR", "Reifenrest % · VL / VR / HL / HR"),
        ["对比两段最快圈"] = ("Compare fastest laps", "Bestzeiten vergleichen"),
        ["截图只用于分组。油量、胎龄或多项设置同时变化时，圈差无法归因于某一项调整。"] =
            ("Screenshots only group laps. Changes in fuel, tyre age or multiple settings prevent attributing a delta to one adjustment.",
             "Screenshots gruppieren die Runden. Bei Unterschieden in Tankfüllung, Reifenalter oder mehreren Einstellungen lässt sich keine einzelne Ursache für den Zeitunterschied bestimmen."),
        ["可试调 / 重复信号"] = ("Tests / Signals", "Tests / Signale"),
        ["核对可调项"] = ("Check garage", "Garage prüfen"),
        ["仅观察"] = ("Observe", "Beobachten"),
        ["可试调"] = ("Test", "Testen"),
        ["仅观察 · 复核条件"] = ("Observation · Checks", "Beobachtung · Prüfen"),
        ["连续完成至少 3 个可比圈，再核对本场车库。轮胎、悬挂、空力和电子系统只有在方向可调且信号重复时才提供试调。"] =
            ("Complete at least 3 comparable laps and check the garage. Tyres, suspension, aero and electronics need repeatable evidence and an available setting.",
             "Mindestens 3 vergleichbare Runden fahren und die Garage prüfen. Reifen, Fahrwerk, Aero und Elektronik erfordern wiederholte Signale und eine verstellbare Option."),
        ["本场车库"] = ("Session garage", "Garage dieser Sitzung"),
        ["调校项目"] = ("Setting", "Einstellung"),
        ["记录值"] = ("Recorded", "Messwert"),
        ["可调方向"] = ("Allowed changes", "Verstellrichtung"),
        ["热压目标 · kPa"] = ("Hot target · kPa", "Warmdruck · kPa"),
        ["热压下限 · kPa"] = ("Min hot pressure · kPa", "Min. Warmdruck · kPa"),
        ["热压上限 · kPa"] = ("Max hot pressure · kPa", "Max. Warmdruck · kPa"),
        ["填入本场允许的更耐久配方名称"] = ("Name of the permitted longer-lasting compound", "Name der erlaubten haltbareren Mischung"),
        ["只选本场车库实际开放的方向，可以双选。灰色方向不可选。"] =
            ("Select one or both directions allowed by this event. Greyed-out options are unavailable.",
             "Nur hier erlaubte Richtungen wählen. Beide sind möglich. Graue Optionen sind gesperrt."),
        ["左前目标复制到已选轮"] = ("Copy FL to selected tyres", "VL für gewählte Reifen"),
        ["保持当前设置，无需回退。"] = ("Keep the current setup. No changes to undo.", "Aktuelles Setup beibehalten. Nichts zurückzusetzen."),
        ["本场使用固定设置"] = ("Fixed setup event", "Festes Setup"),
        ["已选择可调项目"] = ("Settings selected", "Ausgewählte Einstellungen"),
        ["尚未应用"] = ("Not applied", "Noch nicht übernommen"),
        ["本车左右联动"] = ("Left and right linked", "Links und rechts gekoppelt"),
        ["胎压与配方"] = ("Pressures and compounds", "Druck und Mischung"),
        ["按车型资料填写暖胎后的热压范围。没有目标可留空。配方需填入本场允许的更耐久轮胎名称。"] =
            ("Use the car’s warm pressure range. Leave it empty if unknown. For a compound change, enter the legal longer-lasting option.",
             "Warmdruckbereich laut Fahrzeugdaten eintragen. Unbekannte Werte frei lassen. Für den Wechsel die erlaubte haltbarere Mischung nennen."),
        ["悬挂、空力与电控"] = ("Chassis, aero and aids", "Fahrwerk, Aero und Elektronik"),
        ["按物理效果选方向。档位数字不能说明软硬或干预强弱，拿不准时请留空。"] =
            ("Select the physical effect. A higher number may not mean a stiffer bar or stronger intervention. Leave uncertain options blank.",
             "Nach Wirkung auswählen. Stufennummern geben weder Härte noch Eingriffsstärke vor. Im Zweifel frei lassen."),
        ["确认仅对本场生效，随报告导出，不会写入游戏。"] =
            ("Confirmation applies to this session and its reports. The game is read-only.",
             "Gilt nur hier und im Bericht. Das Spiel bleibt unverändert."),
        ["应用并重新分析"] = ("Apply and analyse", "Übernehmen und prüfen"),
        ["恢复自动识别"] = ("Reset to detected", "Automatik wiederherstellen"),
        ["左前冷胎压"] = ("Cold pressure FL", "Kaltdruck VL"),
        ["右前冷胎压"] = ("Cold pressure FR", "Kaltdruck VR"),
        ["左后冷胎压"] = ("Cold pressure RL", "Kaltdruck HL"),
        ["右后冷胎压"] = ("Cold pressure RR", "Kaltdruck HR"),
        ["轮胎配方"] = ("Compound", "Mischung"),
        ["前防倾杆"] = ("Front ARB", "Stabi vorn"),
        ["后防倾杆"] = ("Rear ARB", "Stabi hinten"),
        ["前轴车高"] = ("Front height", "Höhe vorn"),
        ["后轴车高"] = ("Rear height", "Höhe hinten"),
        ["前翼下压力"] = ("Front downforce", "Abtrieb vorn"),
        ["尾翼下压力"] = ("Rear downforce", "Abtrieb hinten"),
        ["ABS 干预"] = ("ABS strength", "ABS-Eingriff"),
        ["TC 干预"] = ("TC strength", "TC-Eingriff"),
        ["不可确认可调范围"] = ("Locked or unclear", "Gesperrt oder unklar"),
        ["LMU 已识别"] = ("From LMU", "Aus LMU"),
        ["需车库确认"] = ("Check garage", "Garage prüfen"),
        ["可调软"] = ("Softer", "Weicher"),
        ["可调硬"] = ("Stiffer", "Härter"),
        ["可减弱"] = ("Weaker", "Schwächer"),
        ["可增强"] = ("Stronger", "Stärker"),
        ["可降低"] = ("Lower", "Senken"),
        ["可提高"] = ("Raise", "Erhöhen"),
        ["有更耐久配方"] = ("Longer-lasting option", "Haltbarere Mischung"),
        ["请补全热压目标，且下限应低于上限。"] = ("Enter a valid hot pressure range.", "Gültigen Warmdruckbereich eingeben."),
        ["请填写车库中可选的更耐久配方名称。"] = ("Name a legal longer-lasting compound.", "Erlaubte haltbarere Mischung eintragen."),
        ["请先打开已识别车型的记录。"] = ("Open a recording with a known car.", "Sitzung mit bekanntem Auto öffnen.")
    };
}
