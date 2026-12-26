namespace ApexTrace.App;

public static partial class LocalizationManager
{
    private static readonly Dictionary<string, (string English, string German)> CoachLabels = new(StringComparer.Ordinal)
    {
        ["驾驶教练"] = ("Driving coach", "Fahrtrainer"),
        ["弯道练习"] = ("Corner drills", "Kurventraining"),
        ["个人目标线"] = ("Personal target line", "Meine Referenzlinie"),
        ["俯视"] = ("Top view", "Draufsicht"),
        ["暂停"] = ("Pause", "Pause"),
        ["该位置有缺口，拖动下方曲线继续"] =
            ("Data gap here. Drag the trace below to continue.", "Datenlücke. Zum Fortsetzen die Kurve unten verschieben."),
        ["循环播放"] = ("Loop", "Schleife"),
        ["返回起点"] = ("Back to start", "Zum Anfang"),
        ["动作位置"] = ("Input point", "Einsatzpunkt"),
        ["区间时间差"] = ("Zone delta", "Zeitdifferenz"),
        ["实跑车速"] = ("Recorded speed", "Fahrtempo"),
        ["拖动曲线定位，正值表示当前圈慢。方向键微调，空格播放。"] =
            ("Drag to seek. Positive means the current lap is slower. Use arrows to step and Space to play.",
             "Zum Springen ziehen. Positiv bedeutet langsamer. Pfeile für Feinschritte, Leertaste zur Wiedergabe."),
        ["下一圈只练一项"] = ("One focus for the next lap", "Ein Ziel für die nächste Runde"),
        ["实跑证据"] = ("Recorded evidence", "Messwerte"),
        ["回放来源圈"] = ("Replay source lap", "Quellrunde zeigen"),
        ["对比实跑圈"] = ("Compare laps", "Runden vergleichen"),
        ["本段实跑最快"] = ("Best in stint", "Stintbestzeit"),
        ["选择本段最快圈"] = ("Select the fastest lap in this stint", "Schnellste Stintrunde auswählen"),
        ["分段理论值"] = ("Best sector sum", "Beste Sektorsumme"),
        ["基准圈"] = ("Base lap", "Basisrunde"),
        ["候选圈"] = ("Candidates", "Kandidaten"),
        ["走线来源"] = ("Line sources", "Herkunft der Linie"),
        ["入弯"] = ("Entry", "Eingang"),
        ["整个弯组"] = ("Whole zone", "Gesamter Abschnitt"),
        ["松刹结束点"] = ("Brake release", "Bremsende"),
        ["转向起点"] = ("Turn-in", "Einlenkpunkt"),
        ["补油起点"] = ("Throttle pickup", "Gasbeginn"),
        ["持续全油门起点"] = ("Sustained full throttle", "Vollgasbeginn"),
        ["稳定制动起点"] = ("Consistent braking point", "Bremspunkt stabilisieren"),
        ["稳定松刹结束点"] = ("Consistent brake release", "Bremsende stabilisieren"),
        ["稳定转向起点"] = ("Consistent turn-in", "Einlenkpunkt stabilisieren"),
        ["稳定补油起点"] = ("Consistent throttle pickup", "Gasbeginn stabilisieren"),
        ["稳定持续全油门起点"] = ("Consistent full throttle", "Vollgasbeginn stabilisieren"),
        ["练习稳定松刹"] = ("Practice smooth brake release", "Gleichmäßig Bremsdruck abbauen"),
        ["练习稳定补油"] = ("Practice smooth throttle pickup", "Gleichmäßig Gas geben"),
        ["核对制动起点"] = ("Check the braking point", "Bremspunkt prüfen"),
        ["核对松刹结束点"] = ("Check brake release", "Bremsende prüfen"),
        ["核对转向起点"] = ("Check turn-in", "Einlenkpunkt prüfen"),
        ["核对补油起点"] = ("Check throttle pickup", "Gasbeginn prüfen"),
        ["核对持续全油门起点"] = ("Check full throttle", "Vollgasbeginn prüfen"),
        ["核对最低车速"] = ("Check minimum speed", "Mindesttempo prüfen"),
        ["核对出口车速"] = ("Check exit speed", "Ausgangstempo prüfen"),
        ["证据圈中位数"] = ("Median of evidence laps", "Median der Belegrunden"),
        ["稍早"] = ("slightly earlier", "etwas früher"),
        ["稍晚"] = ("slightly later", "etwas später"),
        ["暂时没有可核对的弯组差异"] = ("No reliable zone difference yet", "Noch keine belastbare Kurvendifferenz"),
        ["同一驾驶段保持车载设置、胎况和油量相近，连续完成至少 4 个有效圈，确保制动、油门和圈内距离记录完整。"] =
            ("Complete at least 4 consecutive valid laps in one stint with similar settings, tires and fuel. Record brake, throttle and lap distance throughout.",
             "Mindestens 4 gültige Runden hintereinander im selben Stint mit ähnlichen Einstellungen, Reifen und Tankstand fahren. Bremse, Gas und Rundendistanz vollständig aufzeichnen."),
        ["双圈观察 · 尚未证实能够重复"] = ("Two-lap check · Repeatability unconfirmed", "Zwei Runden · Wiederholbarkeit offen"),
        ["尚未找到两圈接近的参考和两圈重复出现的动作差异。"] =
            ("Need two similar reference laps and two laps showing the same input difference.",
             "Zwei ähnliche Referenzrunden und zwei Runden mit derselben Abweichung sind noch nicht belegt."),
        ["按证据圈相对实跑参考的弯组用时差中位数排序。一次只练一项，实测差距不能当作预计收益。"] =
            ("Ranked by median zone time lost to a recorded reference lap. Practice one input at a time. Measured gaps do not predict gains.",
             "Sortiert nach dem Median des Zeitverlusts zur gefahrenen Referenzrunde. Jeweils eine Eingabe üben. Aus den Abständen lässt sich kein Zeitgewinn vorhersagen."),
        ["仅有一组双圈对照，动作与时间差是否重复仍待验证。"] =
            ("Only one lap pair. Check whether the input and time differences recur.",
             "Nur ein Rundenpaar. Prüfen, ob Eingabe- und Zeitunterschied erneut auftreten."),
        ["可在同一赛道位置回看两圈的踏板和车速，检查差距从哪里开始。单次差异不足以决定该提前还是推迟动作。"] =
            ("Compare pedals and speed at the same position to see where the gap opens. One observation cannot tell you to act earlier or later.",
             "Pedale und Tempo beider Runden an derselben Stelle vergleichen. Eine Beobachtung zeigt noch nicht, ob die Eingabe früher oder später erfolgen sollte."),
        ["车速差还不能说明松刹有误。保持制动起点不变，只练在同一处平顺松完刹车，检查最低车速是否稳定。"] =
            ("A speed gap alone cannot establish a brake release error. Keep the braking point fixed, release smoothly at the same spot and check minimum speed for consistency.",
             "Der Tempounterschied allein belegt keinen Fehler beim Lösen der Bremse. Bremspunkt beibehalten, an derselben Stelle gleichmäßig lösen und das Mindesttempo vergleichen."),
        ["出口速度差还不能说明补油有误。只练在同一处平顺补油，观察相似方向盘角度下的出口车速。"] =
            ("The exit speed gap alone cannot establish a throttle error. Practice smooth throttle pickup at one point and compare exit speed at similar steering angles.",
             "Der Unterschied am Ausgang belegt allein keinen Fehler beim Gasgeben. An derselben Stelle gleichmäßig Gas geben und das Ausgangstempo bei ähnlichem Lenkwinkel vergleichen."),
        ["保持设置和胎况一致，在同一驾驶段至少跑 4 个有效圈，核对动作差异和弯组时间差是否一起重现。"] =
            ("Keep settings and tire condition consistent for at least 4 valid laps in one stint. Check whether the input and zone time differences recur together.",
             "Mit gleichen Einstellungen und ähnlichem Reifenzustand mindestens 4 gültige Runden in einem Stint fahren. Prüfen, ob Eingabe- und Zeitunterschied zusammen wiederkehren."),
        ["另看后续直道是否损失时间。"] =
            ("Check the next straight separately for time loss.", "Die folgende Gerade getrennt auf Zeitverlust prüfen."),

        ["尚无完整有效圈。"] = ("No complete valid lap yet.", "Noch keine vollständige gültige Runde."),
        ["所选圈不属于本场完整有效圈，无法作为练习基准。"] =
            ("Choose a complete valid lap from this session as your reference.",
             "Als Referenz eine vollständige gültige Runde dieser Sitzung wählen."),
        ["没有时间和世界位置覆盖整圈的可靠轨迹。"] =
            ("No reliable trace has both timing and world position for a full lap.",
             "Keine verlässliche Spur mit Zeit- und Positionsdaten für eine ganze Runde."),
        ["圈内距离或定位不一致"] = ("Lap distance or position differs", "Rundendistanz oder Position weicht ab"),
        ["缺少可信的左右路面边界"] =
            ("Reliable track edges are missing on one or both sides", "Verlässliche Fahrbahnränder fehlen auf mindestens einer Seite"),
        ["速度或高程不足以验证过渡"] =
            ("Speed or elevation data cannot validate the transition", "Tempo- oder Höhendaten reichen zur Prüfung des Übergangs nicht aus"),
        ["过线附近有缺口，无法保证首尾连续"] =
            ("A data gap near the timing line prevents checking continuity", "Eine Datenlücke an der Zeitmesslinie verhindert die Prüfung des Rundenschlusses"),
        ["过线处位置、车速或行驶方向无法连续衔接"] =
            ("Position, speed or heading does not match across the timing line", "Position, Tempo oder Fahrtrichtung passen an der Zeitmesslinie nicht zusammen"),
        ["直道上没有同时符合边界、位置、航向和车速要求的过渡区"] =
            ("No straight meets all the track edge, position, heading and speed requirements for a transition",
             "Auf keiner Geraden passen Fahrbahnränder, Position, Fahrtrichtung und Tempo für einen Übergang zusammen"),
        ["连续组合未能在计入过渡和测量余量后明显改善整圈"] =
            ("No clear lap time improvement after accounting for transitions and measurement uncertainty",
             "Unter Berücksichtigung von Übergängen und Messunsicherheit ergibt sich kein klarer Zeitvorteil"),
        ["本驾驶段仅一个有效整圈。"] =
            ("Only one complete valid lap in this stint.", "Nur eine vollständige gültige Runde in diesem Stint."),
        ["没有独立的同条件圈。"] =
            ("No independent lap in matching conditions.", "Keine unabhängige Runde unter gleichen Bedingungen."),
        ["圈时取遥测估算。"] = ("Lap time estimated from telemetry.", "Rundenzeit aus Telemetrie geschätzt."),
        ["缺口处不推算时间和位置。"] =
            ("No time or position estimated across gaps.", "Keine Schätzung von Zeit oder Position in Datenlücken.")
    };

    // Match the complete message before the generic separator handling.
    // Carry through measured strings verbatim, including decimal commas.
    private const string CoachPoint = "(制动起点|松刹结束点|转向起点|补油起点|持续全油门起点)";
    private static readonly ReviewTemplate[] CoachTemplates =
    [
        new(@"(\d+) 个可比圈中有 (\d+) 个弯组值得练习",
            "Matched laps · {0}   Zones to practice · {1}", "{0} Vergleichsrunden · {1} Übungen"),
        new(@"([^。]+)。两圈只用于回看，无法据此判断原因。",
            "{0}. These laps are for review only. They cannot establish the cause.",
            "{0}. Die beiden Runden dienen nur zur Ansicht. Die Ursache bleibt offen."),
        new(@"([^。]+)。此处只展示两次实跑的差异。",
            "{0}. Differences between two recorded laps only.",
            "{0}. Gezeigt werden nur Unterschiede zwischen zwei gefahrenen Runden."),
        new(CoachPoint + @"早 ([\d.,]+ m)", "{0} · {1} earlier", "{0} · {1} früher"),
        new(CoachPoint + @"晚 ([\d.,]+ m)", "{0} · {1} later", "{0} · {1} später"),
        new(@"(最低车速|出口车速)高 ([\d.,]+ km/h)", "{0} · {1} higher", "{0} · {1} höher"),
        new(@"(最低车速|出口车速)低 ([\d.,]+ km/h)", "{0} · {1} lower", "{0} · {1} niedriger"),
        new(@"圈 (\d+) 用时 ([\d.,]+ s)，参考圈 (\d+) 用时 ([\d.,]+ s)。",
            "Lap {0} · {1}. Reference lap {2} · {3}.", "Runde {0} · {1}. Referenzrunde {2} · {3}."),
        new(@"参考圈 (\d+) 用时 ([\d.,]+ s)，圈 (\d+) 用时 ([\d.,]+ s)。圈 ([\d、]+) 的中位数为 ([\d.,]+ s)。",
            "Reference lap {0} · {1}. Lap {2} · {3}. Median of laps {4} · {5}.",
            "Referenzrunde {0} · {1}. Runde {2} · {3}. Median der Runden {4} · {5}."),
        new(@"(制动起点|松刹结束点|转向起点|补油起点|持续全油门起点|最低车速|出口车速) · (证据圈中位数|当前圈) ([\d.,]+ (?:m|km/h))，参考圈 ([\d.,]+ (?:m|km/h))。",
            "{0} · {1} {2}, reference lap {3}.", "{0} · {1} {2}, Referenzrunde {3}."),
        new(@"同一位置分段 · 入弯 ([^，]+)，弯中 ([^，]+)，出弯 ([^。]+)。",
            "Fixed boundaries · Entry {0}, mid-corner {1}, exit {2}.",
            "Feste Messpunkte · Eingang {0}, Kurvenmitte {1}, Ausgang {2}."),
        new(@"(当前圈|证据圈中位数) / 参考圈 · 入弯 ([\d., /]+)，最低 ([\d., /]+)，出口 ([\d., /]+ km/h)。",
            "{0} / reference lap · Entry {1}, minimum {2}, exit {3}.",
            "{0} / Referenzrunde · Eingang {1}, Minimum {2}, Ausgang {3}."),
        new(@"后续直道 ([\d.,]+–[\d.,]+ m) 另计 ([^。]+)。",
            "Next straight {0} · {1}, timed separately.", "Folgende Gerade {0} · {1}, separat gemessen."),
        new(@"保持接近的来速，参照 (\d+ m) 附近的路标，只尝试(稍早|稍晚)开始制动。若入弯不稳，回到原来的制动点。",
            "Approach at a similar speed. Use a marker near {0} and try braking {1}. Return to your original point if entry feels unstable.",
            "Mit ähnlichem Tempo anfahren. An einer Markierung bei {0} orientieren und {1} bremsen. Bei instabilem Einlenken zum alten Bremspunkt zurückkehren."),
        new(@"制动起点保持不变，只尝试(稍早|稍晚)完成松刹。参考圈在 (\d+ m) 附近松完刹车。",
            "Keep the braking point fixed and finish releasing the brake {0}. On the reference lap the brake was fully released near {1}.",
            "Bremspunkt beibehalten und die Bremse {0} ganz lösen. In der Referenzrunde war die Bremse bei etwa {1} gelöst."),
        new(@"保持相近的制动节奏，只尝试(稍早|稍晚)开始转向。以 (\d+ m) 附近的路标核对位置。",
            "Keep the braking rhythm consistent. Try turning in {0} and check your position against a marker near {1}.",
            "Bremsrhythmus beibehalten und {0} einlenken. Die Position an einer Markierung bei {1} prüfen."),
        new(@"只练第一次持续补油，参考圈从 (\d+ m) 附近开始。抓地稳定时尝试(稍早|稍晚)补油，出现打滑就回到原节奏。",
            "Focus on sustained throttle pickup, near {0} on the reference lap. Try picking up the throttle {1} when grip is stable. Revert if the wheels spin.",
            "Nur den ersten anhaltenden Gaseinsatz üben, in der Referenzrunde bei etwa {0}. Bei stabilem Grip {1} Gas geben. Bei Schlupf zum alten Rhythmus zurückkehren."),
        new(@"只练从部分油门过渡到持续全油门的节奏。参考圈在 (\d+ m) 附近达到，抓地稳定时尝试(稍早|稍晚)完成过渡。",
            "Focus on the transition to sustained full throttle, near {0} on the reference lap. Try reaching full throttle {1} when grip is stable.",
            "Nur den Übergang von Teillast zu anhaltendem Vollgas üben, in der Referenzrunde bei etwa {0}. Bei stabilem Grip {1} abschließen."),
        new(@"同条件再跑至少 3 个有效圈。比较此弯组的用时中位数和最低车速，检查差距能否反复缩小。(另看后续直道是否损失时间。)?",
            "Run at least 3 more valid laps in similar conditions. Compare median zone time and minimum speed to see if the gap consistently shrinks. {0}",
            "Unter gleichen Bedingungen mindestens 3 weitere gültige Runden fahren. Median der Abschnittszeiten und Mindesttempo vergleichen. Wird die Differenz wiederholt kleiner? {0}"),
        new(@"同条件再跑至少 3 个有效圈。比较此弯组的用时中位数和出口车速，检查差距能否反复缩小。(另看后续直道是否损失时间。)?",
            "Run at least 3 more valid laps in similar conditions. Compare median zone time and exit speed to see if the gap consistently shrinks. {0}",
            "Unter gleichen Bedingungen mindestens 3 weitere gültige Runden fahren. Median der Abschnittszeiten und Ausgangstempo vergleichen. Wird die Differenz wiederholt kleiner? {0}"),
        new(@"按 (\d+) 圈实跑片段组合，含 (\d+) 段直道平滑过渡。圈时为估算，仍需实跑验证。",
            "Laps used · {0}. Smooth transitions on straights · {1}. The lap time is an estimate. Validate it by driving.",
            "Verwendete Runden · {0}. Fließende Übergänge auf Geraden · {1}. Die Rundenzeit ist geschätzt und muss durch Fahren geprüft werden."),
        new(@"缺少同条件圈。(L\d+) ([^。]+)。",
            "No other matching lap. {0} · {1}.", "Keine weitere passende Runde. {0} · {1}."),
        new(@"缺少同条件圈。([^。]+)。", "No other matching lap. {0}.", "Keine weitere passende Runde. {0}."),
        new(@"(\d+) 个可比圈。([^。]+)。", "{0} comparable laps. {1}.", "{0} vergleichbare Runden. {1}."),
        new(@"(本驾驶段仅一个有效整圈。|没有独立的同条件圈。|缺少同条件圈。[^。]+。|\d+ 个可比圈。[^。]+。)保留实跑 (L\d+)。(圈时取遥测估算。)?(缺口处不推算时间和位置。)?",
            "{0} Using recorded lap {1}. {2} {3}", "{0} Gefahrene Runde {1} als Referenz. {2} {3}")
    ];

    private static string? TranslateCoach(string text)
    {
        foreach (var template in CoachTemplates)
        {
            var match = template.Pattern.Match(text);
            if (!match.Success) continue;
            var values = match.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1)
                .Select(g => Translate(g.Value).Replace("、", ", ")).ToArray();
            return string.Format(IsGerman ? template.German : template.English, values)
                .TrimEnd().Replace("  ", " ");
        }
        return null;
    }
}
