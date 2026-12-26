using System.Text.RegularExpressions;

namespace ApexTrace.App;

public static partial class LocalizationManager
{
    private static readonly Dictionary<string, (string English, string German)> SetupLabels = new(StringComparer.Ordinal)
    {
        ["悬挂"] = ("Suspension", "Federung"),
        ["车高"] = ("Ride height", "Fahrhöhe"),
        ["空力"] = ("Aero", "Aerodynamik"),
        ["配方"] = ("Compound", "Mischung"),
        ["整圈"] = ("Full lap", "Ganze Runde"),
        ["前轴"] = ("Front axle", "Vorderachse"),
        ["后轴"] = ("Rear axle", "Hinterachse"),
        ["前轴两轮"] = ("Both fronts", "Beide Vorderreifen"),
        ["后轴两轮"] = ("Both rears", "Beide Hinterreifen"),
        ["热压"] = ("Hot pressure", "Warmdruck"),
        ["胎体温度"] = ("Carcass temperature", "Karkassentemperatur"),
        ["悬挂受力占比"] = ("Suspension force share", "Anteil der Federungskraft"),
        ["动态车高"] = ("Dynamic ride height", "Dynamische Fahrhöhe"),
        ["悬挂压缩"] = ("Suspension compression", "Einfederung"),
        ["横向滑速差"] = ("Lateral slip speed gap", "Differenz der seitlichen Gleitgeschwindigkeit"),
        ["侧向加速度"] = ("Lateral acceleration", "Querbeschleunigung"),
        ["末圈相对首圈"] = ("Last lap minus first lap", "Letzte minus erste Runde"),
        ["平均磨耗读数"] = ("Mean wear reading", "Mittlerer Verschleißwert"),
        ["保持设置不变，在同一位置复测并检查驾驶动作。"] =
            ("Keep the setup unchanged. Repeat at the same point and review your inputs.",
             "Setup unverändert lassen. An derselben Stelle erneut messen und die Eingaben prüfen."),
        ["单凭胎温不能确定冷压方向。目标未知或证据不足时保持原值。"] =
            ("Tread temperatures alone do not establish which way to change cold pressure. Keep it unchanged without a target and supporting data.",
             "Laufflächentemperaturen allein zeigen keine eindeutige Richtung für den Kaltdruck. Ohne Ziel oder ausreichende Daten unverändert lassen."),
        ["只试验干预更强的相邻 ABS 映射。"] =
            ("Test only the adjacent ABS map with stronger intervention.", "Nur das benachbarte ABS-Kennfeld mit stärkerem Eingriff testen."),
        ["只试验干预更强的相邻 TC 映射。"] =
            ("Test only the adjacent TC map with stronger intervention.", "Nur das benachbarte TC-Kennfeld mit stärkerem Eingriff testen."),
        ["只把前防倾杆调软一个可用档位。"] =
            ("Soften only the front anti-roll bar by one available step.", "Nur den vorderen Stabilisator um eine verfügbare Stufe weicher stellen."),
        ["只把后防倾杆调软一个可用档位。"] =
            ("Soften only the rear anti-roll bar by one available step.", "Nur den hinteren Stabilisator um eine verfügbare Stufe weicher stellen."),
        ["只把前车高提高一个可用档位。"] =
            ("Raise only the front ride height by one available step.", "Nur die Fahrhöhe vorn um eine verfügbare Stufe erhöhen."),
        ["只把后车高提高一个可用档位。"] =
            ("Raise only the rear ride height by one available step.", "Nur die Fahrhöhe hinten um eine verfügbare Stufe erhöhen."),
        ["只试验增加前翼下压力的相邻档位。"] =
            ("Test only the adjacent front wing setting with more downforce.", "Nur die benachbarte Frontflügelstufe mit mehr Abtrieb testen."),
        ["只试验增加后翼下压力的相邻档位。"] =
            ("Test only the adjacent rear wing setting with more downforce.", "Nur die benachbarte Heckflügelstufe mit mehr Abtrieb testen."),
        ["若稳定性、区间用时或圈时变差，恢复 A 组基线。"] =
            ("Revert to baseline A if stability, zone time or lap time worsens.", "Bei schlechterer Stabilität, Abschnitts- oder Rundenzeit zu A zurückkehren."),
        ["先复核热压目标、暖胎过程和相同位置的读数。排除长时间滑移。"] =
            ("Check the hot pressure target, warm-up and readings at the same point. Rule out prolonged sliding.",
             "Warmdruckziel, Aufwärmphase und Werte an derselben Stelle prüfen. Langes Rutschen ausschließen."),
        ["冷压变化会影响升温速度和接地状态。不得超出赛事允许范围。"] =
            ("Cold pressure affects warm-up and contact with the road. Stay within event limits.",
             "Der Kaltdruck beeinflusst das Aufwärmen und den Bodenkontakt. Veranstaltungsgrenzen einhalten."),
        ["A、B 各至少 3 圈。比较同位置的热压、胎体温度和区间用时。"] =
            ("At least 3 laps each for A and B. Compare hot pressure, carcass temperature and zone time at the same point.",
             "Je mindestens 3 Runden für A und B. Warmdruck, Karkassentemperatur und Abschnittszeit an derselben Stelle vergleichen."),
        ["核对同弯转向、压路肩和制动重叠。先用一致的入弯动作复测。"] =
            ("Review steering, kerb use and brake overlap in the same corner. First repeat with consistent turn-in.",
             "Lenkung, Kerbnutzung und Bremsüberschneidung in derselben Kurve prüfen. Zuerst mit einheitlichem Einlenken wiederholen."),
        ["悬挂受力不能证明车轮离地。防倾杆变化也会改变另一轴的平衡。"] =
            ("Suspension force alone cannot establish wheel lift. Anti-roll bar changes also affect balance at the other axle.",
             "Die Federungskraft allein belegt kein Abheben des Rads. Änderungen am Stabilisator beeinflussen auch die Balance der anderen Achse."),
        ["A、B 各至少 3 圈。比较该轮受力占比、出口车速和区间用时。"] =
            ("At least 3 laps each for A and B. Compare this wheel’s force share, exit speed and zone time.",
             "Je mindestens 3 Runden für A und B. Kraftanteil dieses Rads, Ausgangstempo und Abschnittszeit vergleichen."),
        ["核对路面起伏和制动点。保持走线一致，检查是否仍出现明显压缩。"] =
            ("Review bumps and braking points. Repeat on the same line to see if heavy compression recurs.",
             "Bodenwellen und Bremspunkte prüfen. Auf derselben Linie auf erneut starke Einfederung achten."),
        ["轮端车高不能证明底板触地。提高车高可能改变气动平衡。"] =
            ("Wheel ride height alone cannot confirm floor contact. Raising the car can shift aero balance.",
             "Die Fahrhöhe am Rad belegt keinen Bodenkontakt des Unterbodens. Eine höhere Fahrhöhe kann die Aerobalance ändern."),
        ["A、B 各至少 3 圈。比较动态车高、悬挂压缩、区间用时和出口车速。"] =
            ("At least 3 laps each for A and B. Compare dynamic ride height, compression, zone time and exit speed.",
             "Je mindestens 3 Runden für A und B. Dynamische Fahrhöhe, Einfederung, Abschnittszeit und Ausgangstempo vergleichen."),
        ["先核对转向幅度、走线、风向和轮胎状态。排除跟车及突然修正。"] =
            ("Check steering input, line, wind direction and tires. Rule out traffic and abrupt corrections.",
             "Lenkeinschlag, Linie, Windrichtung und Reifen prüfen. Windschatten und abrupte Korrekturen ausschließen."),
        ["横向滑速差不能证明空力不足。翼面变化可能增加阻力或改变另一轴的稳定性。"] =
            ("A lateral slip gap alone cannot establish a lack of downforce. Wing changes can add drag or alter stability at the other axle.",
             "Eine Differenz der seitlichen Gleitgeschwindigkeit belegt keinen Abtriebsmangel. Flügeländerungen können den Luftwiderstand oder die Stabilität der anderen Achse verändern."),
        ["A、B 各至少 3 圈。比较同一高速弯的两轴横向滑速差、区间用时和后续直道速度。"] =
            ("At least 3 laps each for A and B. Compare the axle slip gap and zone time in the same fast corner, then speed on the next straight.",
             "Je mindestens 3 Runden für A und B. In derselben schnellen Kurve die Gleitdifferenz der Achsen und Abschnittszeit vergleichen, danach das Tempo auf der Geraden."),
        ["磨耗持续变化且圈速逐圈下降"] =
            ("Wear readings trend as pace falls each lap", "Verschleißtrend und nachlassendes Tempo je Runde"),
        ["核对交通、驾驶节奏和暖胎进度。确认不是跟车或失误造成的连续掉速。"] =
            ("Review traffic, consistency and warm-up. Rule out other cars or mistakes before attributing the drop.",
             "Verkehr, Rhythmus und Aufwärmphase prüfen. Andere Fahrzeuge oder Fehler als Grund für den Tempoverlust ausschließen."),
        ["磨耗不能单独解释掉速。耐久配方可能升温较慢，短距离抓地力也可能下降。"] =
            ("Wear alone cannot explain the pace loss. A longer-lasting compound may warm up slowly and reduce short-run grip.",
             "Verschleiß allein erklärt den Tempoverlust nicht. Eine haltbarere Mischung kann sich langsamer erwärmen und auf kurzen Läufen weniger Grip bieten."),
        ["保持起步油量和胎龄相近。比较相同长度驾驶段的圈时趋势和磨耗变化。"] =
            ("Match starting fuel and tire age. Compare lap time trends and wear over equal-length stints.",
             "Mit ähnlichem Startkraftstoff und Reifenalter fahren. Zeit- und Verschleißverlauf über gleich lange Stints vergleichen."),
        ["若升温、稳定性或长距离圈速变差，恢复原配方。"] =
            ("Revert to the original compound if warm-up, stability or long-run pace worsens.",
             "Bei schlechterem Aufwärmen, geringerer Stabilität oder nachlassendem Langstreckentempo zur ursprünglichen Mischung zurückkehren."),
        ["同段对比"] = ("Compare zone", "Vergleichen"),
        ["该位置没有可比圈。"] = ("No matching lap at this position.", "Keine passende Runde an dieser Stelle."),
        ["区间用时"] = ("Zone time", "Abschnittszeit"),
        ["出口车速"] = ("Exit speed", "Ausgangstempo"),
        ["胎压"] = ("Pressure", "Druck"),
        ["中部相对两肩温差"] = ("Center − shoulders", "Mitte − Schultern"),
        ["左肩温度"] = ("Left shoulder", "Linke Schulter"),
        ["中部温度"] = ("Tread center", "Laufflächenmitte"),
        ["右肩温度"] = ("Right shoulder", "Rechte Schulter"),
        ["入口车速"] = ("Entry speed", "Eingangstempo"),
        ["最低车速"] = ("Min. speed", "Min. Tempo"),
        ["制动时长"] = ("Brake time", "Bremsdauer"),
        ["高油门时长"] = ("High throttle", "Viel Gas"),
        ["制动均值"] = ("Mean brake", "Ø Bremse"),
        ["油门均值"] = ("Mean throttle", "Ø Gas"),
        ["介入时长"] = ("Active time", "Eingriffsdauer"),
        ["介入占比"] = ("Active share", "Aktivanteil"),
        ["ABS 介入"] = ("ABS active", "ABS aktiv"),
        ["TC 介入"] = ("TC active", "TC aktiv"),
        ["正值在右，每个弯组独立缩放。"] = ("Positive = right. Each zone has its own scale.", "Positiv = rechts. Jede Zone hat eine eigene Skala."),
        ["缺少车载设置或制动偏置"] = ("Missing controls or brake bias", "Bordeinstellungen oder Bremsbalance fehlen"),
        ["先保持当前设置。若有明确症状，在同一弯道重复操作并记录。"] =
            ("Keep the current setup. If a symptom is clear, repeat and record the same inputs in that corner.",
             "Setup beibehalten. Bei einem klaren Symptom dieselben Eingaben in der Kurve wiederholen und aufzeichnen."),
        ["开启 LMU 实时采集。"] = ("Start live capture in LMU.", "LMU-Live-Aufnahme starten."),
        ["无法复核有效遥测时长"] = ("Telemetry duration unverified", "Messdauer unbestätigt"),
        ["制动 ≥15% 时长"] = ("Brake ≥15%", "Bremse ≥15 %"),
        ["高油门 ≥65% 时长"] = ("Throttle ≥65%", "Gas ≥65 %"),
        ["缺少记录标识、车辆或赛道名称。"] = ("Missing session ID, car or track name.", "Sitzungs-ID, Fahrzeug- oder Streckenname fehlt."),
        ["同组含有重复圈次。"] = ("Duplicate lap within the group.", "Doppelte Runde in einer Gruppe."),
        ["采样频率"] = ("Sample rate", "Abtastrate"),
        ["打开记录库"] = ("Open sessions", "Sitzungen öffnen"),
        ["导入最新 LMU 遥测"] = ("Import latest LMU data", "LMU-Daten importieren"),
        ["记录时长"] = ("Duration", "Dauer"),
        ["驾驶概览"] = ("Driving overview", "Fahrübersicht"),
        ["开始记录"] = ("Start recording", "Aufnahme starten"),
        ["有效圈 / 完整圈"] = ("Valid / complete", "Gültig / vollständig"),
        ["最快有效圈"] = ("Best valid lap", "Beste gültige Runde"),
        ["先进入 LMU 赛道并启用 Enable Plugins，或从记录库打开之前的驾驶记录。"] =
            ("Go on track in LMU with Enable Plugins turned on, or open a saved session.",
             "In LMU „Enable Plugins“ einschalten und auf die Strecke gehen oder eine gespeicherte Sitzung öffnen."),
        ["可比组优先"] = ("Comparable laps first", "Vergleichbare zuerst"),
        ["两次短跑尽量采用相同起步油量和暖胎方式。"] =
            ("Match the starting fuel and tire warm-up for both short runs.",
             "Für beide kurzen Läufe möglichst die gleiche Startfüllung und Aufwärmroutine wählen."),
        ["LMU 官方 DuckDB（只读）"] = ("Official LMU DuckDB (read-only)", "LMU DuckDB (nur Lesen)"),
        ["LMU_Data（只读）"] = ("LMU_Data (read-only)", "LMU_Data (nur Lesen)"),
        [".apextrace 包"] = (".apextrace package", ".apextrace-Paket"),
        ["降水概率 --"] = ("Rain --", "Regen --"),
        ["LMU 已检测 / 等待接口"] = ("LMU found, waiting for data", "LMU erkannt, warte auf Daten"),
        ["正在只读导入 LMU 原生 DuckDB…"] = ("Importing LMU DuckDB in read-only mode…", "LMU DuckDB wird schreibgeschützt importiert…"),
        ["未发现非空 LMU DuckDB 遥测。"] = ("No nonempty LMU DuckDB recordings found.", "Keine LMU-DuckDB-Aufzeichnung mit Daten gefunden."),
        ["未找到官方 Support\\SharedMemoryInterface 目录。"] =
            ("Official Support\\SharedMemoryInterface directory not found.",
             "Offizieller Ordner Support\\SharedMemoryInterface fehlt."),
        ["当前程序架构或官方头文件组合未通过验证，实时采集已停用。"] =
            ("Live capture is disabled. The architecture or official headers could not be verified.",
             "Live-Aufnahme deaktiviert. Architektur oder offizielle Header konnten nicht geprüft werden."),
        ["已验证官方头文件。LMU 当前未运行，可只读导入原生 DuckDB 遥测。"] =
            ("Official headers verified. LMU is offline. You can import native DuckDB data in read-only mode.",
             "Offizielle Header geprüft. LMU läuft nicht. Ein schreibgeschützter Import von DuckDB-Daten ist möglich."),
        ["已检测到 LMU，但 LMU_Data 尚不可读。请在 Gameplay 中启用 Plugins 并进入赛道。"] =
            ("LMU found, waiting for LMU_Data. Enable Plugins in Gameplay and go on track.",
             "LMU erkannt, warte auf LMU_Data. Unter Gameplay die Plugins aktivieren und auf die Strecke gehen."),
        ["已通过只读权限打开 LMU_Data，Header 与 V1 映射匹配。"] =
            ("LMU_Data opened read-only. Headers match V1.",
             "LMU_Data schreibgeschützt geöffnet. Header entsprechen V1."),
        ["Broadcast 赛道参考不可用，使用遥测回退。"] =
            ("No broadcast track reference. Using telemetry.",
             "Keine Streckenreferenz über Broadcast. Telemetrie wird verwendet."),
        ["已载入 LMU 当前布局参考。"] = ("Loaded the current LMU layout reference.", "Referenz für das aktuelle LMU-Layout geladen."),
        ["LMU 官方 DuckDB 仅包含一段非完整记录；未检测到完整圈，因此暂不生成分圈分析与建议。"] =
            ("This LMU DuckDB file contains a partial run. Lap analysis and setup advice need complete laps.",
             "Die LMU-DuckDB-Datei enthält nur einen Teilabschnitt. Rundenanalyse und Setup-Tipps benötigen vollständige Runden."),
        ["本场诊断"] = ("Diagnosis", "Diagnose"),
        ["查看双圈对比"] = ("Compare laps", "Runden vergleichen"),
        ["查找设置或症状"] = ("Search settings or symptoms", "Einstellung oder Symptom suchen"),
        ["车辆设置"] = ("Car setup", "Fahrzeugsetup"),
        ["单项试调"] = ("Test one change", "Eine Änderung testen"),
        ["导出复盘报告"] = ("Export review", "Bericht exportieren"),
        ["调校手册"] = ("Setup guide", "Leitfaden"),
        ["读取来源"] = ("Data source", "Datenquelle"),
        ["段 / 圈"] = ("Run/lap", "St./Rd."),
        ["恢复基线"] = ("When to revert", "Wann zurücksetzen"),
        ["回放证据圈"] = ("Replay lap", "Runde ansehen"),
        ["记录中的设置值"] = ("Recorded settings", "Erfasste Einstellungen"),
        ["解除锁定"] = ("Unlock", "Freigeben"),
        ["可比圈 / 有效圈"] = ("Comparable / valid", "Vergleichbar / gültig"),
        ["可比圈加入 A"] = ("Add matching laps to A", "Passende Runden zu A"),
        ["可比圈加入 B"] = ("Add matching laps to B", "Passende Runden zu B"),
        ["两组差异"] = ("Group differences", "Gruppenvergleich"),
        ["留意风险"] = ("Risks", "Risiken"),
        ["没有匹配的条目"] = ("No matches", "Keine Treffer"),
        ["每组至少 3 圈，组内设置一致。先比较圈时中位数和跨度，再看目标信号是否改善。时间差为负代表 B 用时更短。"] =
            ("Use at least 3 laps per group with consistent settings. Compare median lap time and range, then check the target signal. A negative time delta means B is faster.",
             "Je Gruppe mindestens 3 Runden mit gleichen Einstellungen wählen. Erst Median und Spannweite der Rundenzeiten, dann das Zielsignal vergleichen. Bei negativer Zeitdifferenz ist B schneller."),
        ["判读方法"] = ("Reading the results", "Ergebnisse einordnen"),
        ["清空选择"] = ("Clear", "Leeren"),
        ["圈时"] = ("Time", "Zeit"),
        ["如何获得调校建议"] = ("Getting setup advice", "Setup-Tipps erhalten"),
        ["如何验证"] = ("How to verify", "So lässt es sich prüfen"),
        ["赛道、车辆、轮胎与油量应相近。只能核对记录中可读取的设置，车库其他改动请自行确认。"] =
            ("Match the track, car, tires and fuel load. Only recorded controls can be checked. Confirm other changes in the garage.",
             "Strecke, Auto, Reifen und Kraftstoffmenge angleichen. Nur erfasste Einstellungen lassen sich prüfen. Weitere Änderungen in der Garage kontrollieren."),
        ["筛选结果"] = ("Screening", "Auswahl"),
        ["设置以游戏车库为准。此页只读，不能确认当前赛事是否允许修改。"] =
            ("Verify the setup in the game garage. This read-only view cannot confirm which changes the event permits.",
             "Maßgeblich ist die Garage im Spiel. Diese schreibgeschützte Ansicht zeigt nicht, welche Änderungen das Rennen erlaubt."),
        ["锁定 A"] = ("Lock A", "A fixieren"),
        ["通用调校手册"] = ("General setup guide", "Allgemeiner Setup-Leitfaden"),
        ["下一组练习"] = ("Next practice run", "Nächster Trainingslauf"),
        ["先复核驾驶差异"] = ("Review driving differences first", "Zuerst Fahrweise vergleichen"),
        ["先检查驾驶动作"] = ("Check driving inputs first", "Zuerst Fahrereingaben prüfen"),
        ["先跑出稳定的基线圈。系统会检查同一路段的 ABS、TC 介入和重复出现的胎面温差，列出支持每条建议的圈次。"] =
            ("Set a consistent baseline first. ApexTrace checks for recurring ABS and TC activity and tread temperature differences in the same zone. Each finding lists the relevant laps.",
             "Zuerst konstante Basisrunden fahren. ApexTrace prüft wiederholte ABS- und TC-Eingriffe sowie Temperaturunterschiede der Lauffläche im selben Abschnitt. Jeder Befund nennt die betreffenden Runden."),
        ["现象与调整方向"] = ("Symptoms and adjustments", "Symptome und Einstellungen"),
        ["选好初始设置的 A 组并锁定，打开调整后的记录加入 B 组。每组至少 3 圈。"] =
            ("Select and lock baseline A. Open the session after the change and add its laps to B. Choose at least 3 laps per group.",
             "Basis A wählen und fixieren. Sitzung nach der Änderung öffnen und Runden zu B hinzufügen. Je Gruppe mindestens 3 Runden wählen."),
        ["选择 A/B 对照圈"] = ("Choose A/B laps", "A/B-Runden wählen"),
        ["选择对照圈"] = ("Select comparison laps", "Vergleichsrunden wählen"),
        ["已有两组记录"] = ("Already recorded two runs?", "Zwei Läufe aufgezeichnet?"),
        ["以下方向按症状查阅，独立于本场诊断。请先确认车辆支持该项调整。"] =
            ("Look up symptoms independently of this session’s diagnosis. Check that your car allows the adjustment first.",
             "Hinweise nach Symptomen, unabhängig von der Sitzungsdiagnose. Zuerst prüfen, ob die Einstellung am Fahrzeug verfügbar ist."),
        ["油量"] = ("Fuel", "Sprit"),
        ["指标"] = ("Metric", "Messgröße"),
        ["重复信号"] = ("Recurring patterns", "Wiederholte Signale"),
        ["A 为原设定，B 为单项改动后。仅列出单圈数据合格的圈次，点选 A 或 B 加入，再点一次移除。"] =
            ("A is the baseline, B has one change. Only eligible laps appear. Click A or B to add a lap, then click again to remove it.",
             "A ist die Basis, B enthält eine Änderung. Nur geeignete Runden erscheinen. A oder B zum Hinzufügen anklicken, erneut zum Entfernen."),
        ["A/B 验证"] = ("A/B test", "A/B-Test"),
        ["等待采集结束"] = ("Waiting for recording to finish", "Warte auf Aufnahmeende"),
        ["Unavailable"] = ("Unavailable", "Nicht verfügbar"),
        ["LMU_Data telemetry controls (read-only)"] = ("LMU_Data telemetry controls (read-only)", "LMU_Data Bordeinstellungen (nur Lesen)"),
        ["LMU native DuckDB metadata (read-only)"] = ("LMU native DuckDB metadata (read-only)", "LMU DuckDB-Metadaten (nur Lesen)"),
        ["Traction control"] = ("Traction control", "Traktionskontrolle"),
        ["TC slip"] = ("TC slip", "TC-Schlupf"),
        ["TC cut"] = ("TC cut", "TC-Leistungsreduzierung"),
        ["Motor map"] = ("Motor map", "Motorkennfeld"),
        ["Migration"] = ("Brake migration", "Bremsmigration"),
        ["Front anti-roll bar"] = ("Front anti-roll bar", "Stabilisator vorn"),
        ["Rear anti-roll bar"] = ("Rear anti-roll bar", "Stabilisator hinten"),
        ["Brake bias (rear)"] = ("Rear brake bias", "Bremsanteil hinten"),
        ["显示本场最后一次可读的车载设置。共享内存未提供完整的车库文件，ApexTrace 不写回游戏。"] =
            ("Last readable settings in this session. Shared memory does not contain the full garage file. ApexTrace never writes to the game.",
             "Zuletzt lesbare Einstellungen der Sitzung. Der gemeinsame Speicher enthält keine vollständige Setup-Datei. ApexTrace schreibt nichts ins Spiel."),
        ["本场没有可读取的车辆设置。"] = ("No readable setup data in this session.", "Keine lesbaren Fahrzeugeinstellungen in dieser Sitzung."),
        ["未发现遥测/事件表"] = ("No telemetry or event tables found.", "Keine Telemetrie- oder Ereignistabellen gefunden."),
        ["未找到同目录 config.json，无法核对关闭的通道；游戏未写入原始记录的数据不能事后恢复。"] =
            ("No config.json found beside the recording. Disabled channels cannot be checked. Unrecorded data cannot be recovered.",
             "Keine config.json neben der Aufnahme. Deaktivierte Kanäle lassen sich nicht prüfen. Fehlende Daten sind nicht wiederherstellbar."),
        ["已核对同目录 config.json：其中列出的通道和事件均出现在本次原始记录中。游戏配置中未启用的通道仍无法从该记录恢复。"] =
            ("All channels and events listed in config.json are present. Disabled channels cannot be recovered from this session.",
             "Alle in config.json aufgeführten Kanäle und Ereignisse sind vorhanden. Deaktivierte Kanäle sind nicht wiederherstellbar."),
        ["需在 LMU 遥测设置中启用并重新记录；ApexTrace 只读，不会修改游戏配置。"] =
            ("Enable them in LMU telemetry settings and record again. ApexTrace does not change game settings.",
             "In den LMU-Telemetrieeinstellungen aktivieren und erneut aufzeichnen. ApexTrace ändert keine Spieleinstellungen."),
        ["制动时 ABS 反复介入"] = ("Repeated ABS activity under braking", "Wiederholte ABS-Eingriffe beim Bremsen"),
        ["加速时 TC 反复介入"] = ("Repeated TC activity under acceleration", "Wiederholte TC-Eingriffe beim Beschleunigen"),
        ["ABS 反复介入，先统一制动动作"] = ("Repeated ABS activity. Match braking inputs first.", "Wiederholte ABS-Eingriffe. Zuerst gleichmäßig bremsen."),
        ["TC 反复介入，先统一加速动作"] = ("Repeated TC activity. Match throttle inputs first.", "Wiederholte TC-Eingriffe. Zuerst gleichmäßig Gas geben."),
        ["先检查刹车起点和松刹节奏。保持走线一致，核对压路肩、重刹和转向重叠的位置。"] =
            ("Check the braking point and release timing. Hold a consistent line and check where kerb contact, hard braking and steering overlap.",
             "Bremspunkt und Lösen der Bremse prüfen. Bei gleicher Linie auf gleichzeitigen Randsteinkontakt, starkes Bremsen und Lenken achten."),
        ["先核对开油点、挡位和方向盘回正进度。压路肩或过早大油门也可能触发 TC。"] =
            ("Check throttle pick-up, gear and steering unwind. Kerb contact or too much throttle too early can also trigger TC.",
             "Gasbeginn, Gang und Zurücklenken prüfen. Randsteine oder zu frühes starkes Gasgeben können ebenfalls die TC auslösen."),
        ["保持车辆设置不变，只统一刹车起点。若差异仍大，先不改车。"] =
            ("Keep the setup and match only the braking point. If inputs still vary widely, defer setup changes.",
             "Setup beibehalten und nur den Bremspunkt angleichen. Bei großen Unterschieden noch nichts am Auto verändern."),
        ["保持车辆设置不变，只统一油门起点。若差异仍大，先不改车。"] =
            ("Keep the setup and match only the throttle pick-up point. If inputs still vary widely, defer setup changes.",
             "Setup beibehalten und nur den Gasbeginn angleichen. Bei großen Unterschieden noch nichts am Auto verändern."),
        ["若确认重复锁轮且车辆允许，仅试验干预更强的 ABS 映射。映射方向未知或设置固定时保持原值。"] =
            ("If wheels repeatedly lock and the car allows it, test only a stronger ABS map. Keep the original value if the effect is unknown or the setup is fixed.",
             "Bei wiederholtem Blockieren nur ein stärker eingreifendes ABS-Kennfeld testen, falls einstellbar. Bei unbekannter Wirkung oder festem Setup den Wert belassen."),
        ["若确认没有持续空转却反复断动力，且车辆允许，仅试验减弱 TC 动力削减。方向未知或设置固定时保持原值。"] =
            ("If power cuts recur without sustained wheelspin, test only a weaker TC power cut if adjustable. Keep the original value if the effect is unknown or the setup is fixed.",
             "Bei wiederholten Leistungseingriffen ohne anhaltenden Schlupf nur die TC-Leistungsreduzierung abschwächen, falls einstellbar. Bei unbekannter Wirkung oder festem Setup den Wert belassen."),
        ["介入也可能是正常保护。削弱干预可能增加锁轮，干预过强可能影响减速。"] =
            ("Intervention may be normal protection. Weaker ABS can increase lockups. Excessive intervention can reduce deceleration.",
             "Der Eingriff kann normal sein. Schwächeres ABS kann öfter zum Blockieren führen, zu starkes ABS die Verzögerung mindern."),
        ["介入本身不能证明损失。过低的削减可能加剧空转，过高可能限制加速。"] =
            ("TC activity alone does not prove time loss. Too little cut may increase wheelspin. Too much can limit acceleration.",
             "Ein TC-Eingriff allein belegt keinen Zeitverlust. Zu wenig Reduzierung fördert Schlupf, zu viel bremst die Beschleunigung."),
        ["A、B 各至少 3 个相近条件的有效圈。比较同一区间的制动距离、区间用时和最低速度，再核对整圈中位数。"] =
            ("Run at least 3 similar valid laps for A and B each. Compare braking distance, time and minimum speed in the same zone, then median lap times.",
             "Jeweils mindestens 3 vergleichbare gültige Runden mit A und B fahren. Bremsweg, Zeit und Minimaltempo im selben Abschnitt vergleichen, dann die mediane Rundenzeit."),
        ["A、B 各至少 3 个相近条件的有效圈。比较同一区间的区间用时、出口速度和 TC 介入时长，再核对整圈中位数。"] =
            ("Run at least 3 similar valid laps for A and B each. Compare time, exit speed and TC duration in the same zone, then median lap times.",
             "Jeweils mindestens 3 vergleichbare gültige Runden mit A und B fahren. Zeit, Ausgangstempo und TC-Dauer im selben Abschnitt vergleichen, dann die mediane Rundenzeit."),
        ["若制动稳定性或区间用时变差，恢复 A 组的设置和动作。"] =
            ("Restore A’s setup and inputs if braking stability or zone time worsens.",
             "Bei schlechterer Bremsstabilität oder Abschnittszeit wieder Setup und Fahrweise von A verwenden."),
        ["若加速稳定性或区间用时变差，恢复 A 组的设置和动作。"] =
            ("Restore A’s setup and inputs if stability under acceleration or zone time worsens.",
             "Bei schlechterer Beschleunigungsstabilität oder Abschnittszeit wieder Setup und Fahrweise von A verwenden."),
        ["先排除压路肩、滑移和暖胎进度差异。核对同弯走线与转向角，再检查热态胎压。"] =
            ("Rule out kerb contact, sliding and uneven warm-up. Compare lines and steering in that corner, then check hot pressures.",
             "Randsteine, Rutschen und Unterschiede beim Aufwärmen ausschließen. Linie und Lenkwinkel in derselben Kurve vergleichen, dann den Warmdruck prüfen."),
        ["转向负荷和外倾角也会影响胎温。只凭胎温调整可能损失抓地力。"] =
            ("Cornering load and camber also affect tire temperatures. Adjusting on temperature alone may cost grip.",
             "Kurvenlast und Sturz beeinflussen ebenfalls die Reifentemperatur. Änderungen allein nach Temperatur können Grip kosten."),
        ["A、B 各至少 3 个相近条件的有效圈。比较同一弯的三段胎温、热压和区间用时。"] =
            ("Run at least 3 similar valid laps for A and B each. Compare all three tread temperatures, hot pressure and time through the same corner.",
             "Jeweils mindestens 3 vergleichbare gültige Runden mit A und B fahren. In derselben Kurve alle drei Laufflächentemperaturen, Warmdruck und Zeit vergleichen."),
        ["若热压偏差增大、抓地变差或区间用时变长，恢复 A 组胎压。"] =
            ("Restore A’s pressures if hot pressure drifts further from target, grip drops or zone time increases.",
             "Bei größerer Warmdruckabweichung, weniger Grip oder längerer Abschnittszeit die Reifendrücke von A wiederherstellen."),
        ["刹车 ≥15%"] = ("brake ≥15%", "Bremse ≥15 %"),
        ["油门 ≥65%、刹车 <5%"] = ("throttle ≥65%, brake <5%", "Gas ≥65 %, Bremse <5 %"),
        ["刹车"] = ("Brake", "Bremse"),
        ["油门"] = ("Throttle", "Gas"),
        ["偏热"] = ("hotter", "wärmer"),
        ["偏冷"] = ("cooler", "kälter"),
        ["高于"] = ("above", "über"),
        ["低于"] = ("below", "unter"),
        ["降低"] = ("reduce", "senken"),
        ["提高"] = ("raise", "erhöhen"),
        ["等待已完成的记录"] = ("Waiting for a completed session", "Warte auf abgeschlossene Sitzung"),
        ["尚未选择记录"] = ("No session selected", "Keine Sitzung ausgewählt"),
        ["打开记录或完成采集后，查看可比圈。"] =
            ("Open a session or finish recording to see comparable laps.",
             "Sitzung öffnen oder Aufnahme beenden, um vergleichbare Runden anzuzeigen."),
        ["纳入"] = ("Included", "Enthalten"),
        ["其他条件组"] = ("Other group", "Andere Gruppe"),
        ["已导出"] = ("Exported", "Exportiert"),
        ["该位置有缺口，请改选证据圈。"] = ("Data gap at this point. Choose another lap.", "Datenlücke an dieser Stelle. Andere Runde wählen."),
        ["可锁定 A 组，再打开同车同布局的另一份记录。"] =
            ("Lock A before opening another session for the same car and layout.",
             "A vor dem Öffnen einer anderen Sitzung mit demselben Auto und Layout fixieren."),
        ["A 组已锁定至本次退出应用。"] = ("A stays locked until you exit.", "A bleibt bis zum Beenden fixiert."),
        ["可比圈不足 3 圈，暂缓调校"] =
            ("Fewer than 3 comparable laps. Keep the setup for now.",
             "Weniger als 3 vergleichbare Runden. Setup vorerst beibehalten."),
        ["未检出稳定复现的信号"] = ("No consistent pattern detected", "Kein wiederkehrendes Muster erkannt"),
        ["保持车载设置、轮胎和天气一致，在同一驾驶段连续完成至少 3 个节奏相近的有效圈。"] =
            ("Run at least 3 consecutive valid laps at a similar pace in one stint. Keep controls, tires and weather consistent.",
             "In einem Stint mindestens 3 gültige Runden in Folge mit ähnlichem Tempo, gleichen Einstellungen, Reifen und Wetter fahren."),
        ["先保持当前设置。若有明确症状，在相同弯道重复操作并记录。"] =
            ("Keep the current setup. If a symptom is clear, repeat and record the same inputs in that corner.",
             "Setup beibehalten. Bei einem klaren Symptom dieselben Eingaben in der Kurve wiederholen und aufzeichnen."),
        ["先在相同弯道复核驾驶动作。只有重复现象仍存在且车辆允许调整时，才做单变量对照。"] =
            ("Review inputs in the same corner. Test one change only if the pattern persists and the car allows it.",
             "Eingaben in derselben Kurve prüfen. Nur bei anhaltendem Muster und verstellbarem Setup eine einzelne Änderung testen."),
        ["缺少满足筛选条件的记录。"] = ("No laps meet the criteria.", "Keine Runde erfüllt die Kriterien."),
        ["缺少有效圈时"] = ("Missing lap time", "Rundenzeit fehlt"),
        ["圈次不属于本记录"] = ("Different session", "Andere Sitzung"),
        ["缺少连续遥测"] = ("Incomplete telemetry", "Telemetrie lückenhaft"),
        ["圈次与遥测时钟不符"] = ("Lap and telemetry clocks differ", "Abweichende Zeitbasis"),
        ["缺少环境数据"] = ("Missing conditions", "Umweltdaten fehlen"),
        ["含维修区样本"] = ("Pit lane samples", "Boxengassendaten"),
        ["计分未确认有效圈"] = ("Lap not confirmed by timing", "Runde unbestätigt"),
        ["含无效圈标记"] = ("Invalid lap flag", "Ungültig markiert"),
        ["轮胎损伤"] = ("Tire damage", "Reifenschaden"),
        ["缺少车载设置"] = ("Missing control settings", "Bordeinstellungen fehlen"),
        ["圈内 ABS 设置变化"] = ("ABS changed during lap", "ABS in Runde geändert"),
        ["圈内 TC 设置变化"] = ("TC changed during lap", "TC in Runde geändert"),
        ["圈内车载设置变化"] = ("Controls changed during lap", "Einstellungen geändert"),
        ["制动偏置变化或缺失"] = ("Brake bias changed or missing", "Bremsbalance fehlt oder variiert"),
        ["缺少轮胎配方"] = ("Unknown tire compound", "Reifenmischung fehlt"),
        ["轮胎配方变化"] = ("Tire compound changed", "Reifenmischung geändert"),
        ["缺少油量数据"] = ("Missing fuel data", "Kraftstoffdaten fehlen"),
        ["缺少赛道温度或雨湿数据"] = ("Track temperature or rain/wetness missing", "Streckentemperatur oder Nässe fehlt"),
        ["圈内路况变化"] = ("Conditions changed during lap", "Streckenzustand geändert"),
        ["时间轴异常"] = ("Invalid timeline", "Zeitachse fehlerhaft"),
        ["加油或车辆重置"] = ("Refueling or car reset", "Tanken oder Zurücksetzen"),
        ["计分车辆变化"] = ("Timed vehicle changed", "Fahrzeugwechsel"),
        ["有效遥测时长与圈时不符"] = ("Telemetry duration differs from lap time", "Messdauer weicht von Rundenzeit ab"),
        ["距离覆盖不足"] = ("Insufficient distance coverage", "Distanz unvollständig"),
        ["未选择圈次"] = ("No laps selected", "Keine Runde ausgewählt"),
        ["缺少可比条件"] = ("Missing comparison data", "Vergleichsdaten fehlen"),
        ["驾驶段不同"] = ("Different stints", "Verschiedene Stints"),
        ["圈次重复"] = ("Duplicate lap", "Doppelte Runde"),
        ["轮胎配方不同"] = ("Different tire compounds", "Unterschiedliche Reifenmischungen"),
        ["单轮磨损相差超过 6 个百分点"] =
            ("Tire wear differs by over 6 percentage points on one wheel",
             "Reifenverschleiß an einem Rad weicht um über 6 Prozentpunkte ab"),
        ["单轮胎体温差超过 15 °C"] = ("Carcass temperatures differ by over 15 °C on one wheel", "Karkassentemperatur an einem Rad weicht um über 15 °C ab"),
        ["油量相差超过 12 L"] = ("Fuel loads differ by over 12 L", "Kraftstoffmenge weicht um über 12 L ab"),
        ["赛道温差超过 3 °C"] = ("Track temperatures differ by over 3 °C", "Streckentemperatur weicht um über 3 °C ab"),
        ["雨量、湿度或抓地等级不同"] = ("Rain, wetness or grip level differs", "Regen, Nässe oder Grip unterschiedlich"),
        ["布局长度不一致"] = ("Different layout lengths", "Unterschiedliche Streckenlängen"),
        ["车载设置不同"] = ("Different control settings", "Bordeinstellungen unterschiedlich"),
        ["圈时跨度超过 3%"] = ("Lap time spread exceeds 3%", "Streuung der Rundenzeiten über 3 %"),
        ["车辆或赛道布局不一致。请更换基线。"] = ("Car or track layout differs. Select another baseline.", "Anderes Fahrzeug oder Layout. Andere Basis wählen."),
        ["两组含有同一圈，无法独立比较。"] = ("The groups share a lap. Use independent groups.", "Eine Runde ist in beiden Gruppen. Getrennte Gruppen bilden."),
        ["可读取的车载设置未变，车库改动需自行核实。"] =
            ("Recorded controls are unchanged. Verify garage changes manually.",
             "Erfasste Einstellungen unverändert. Änderungen in der Garage selbst prüfen."),
        ["多个车载参数同时变化。请保持其余参数一致再比较。"] =
            ("Several settings changed. Keep all but one fixed before comparing.",
             "Mehrere Einstellungen geändert. Für den Vergleich nur eine ändern."),
        ["圈时中位数"] = ("Median lap time", "Rundenzeit (Median)"),
        ["圈时跨度"] = ("Lap time range", "Spannweite"),
        ["制动时 ABS 介入"] = ("ABS under braking", "ABS beim Bremsen"),
        ["高油门 TC 介入"] = ("TC at high throttle", "TC bei viel Gas"),
        ["圈中油量"] = ("Mid-lap fuel", "Sprit in Rundenmitte"),
        ["两组圈时范围有重叠。恢复 A 组设置后复测，检查差异能否复现。"] =
            ("Lap times overlap. Restore setup A and retest to see if the difference repeats.",
             "Rundenzeiten überschneiden sich. Setup A wiederherstellen und prüfen, ob der Unterschied erneut auftritt."),
        ["两组圈时范围分离。仍需恢复 A 组复测，排除熟练度、胎耗和赛道变化。"] =
            ("Lap times do not overlap. Retest A to check for learning, tire wear and track changes.",
             "Rundenzeiten überschneiden sich nicht. A erneut testen, um Übung, Reifenverschleiß und Streckenänderungen auszuschließen."),
        ["至少需要 3 个有效圈。"] = ("Select at least 3 valid laps.", "Mindestens 3 gültige Runden wählen."),
        ["同组应来自同一条记录、车辆和布局。"] =
            ("Use one session, car and layout within each group.",
             "Je Gruppe dieselbe Sitzung, dasselbe Fahrzeug und dasselbe Layout verwenden."),
        ["A 组"] = ("Group A", "Gruppe A"),
        ["B 组"] = ("Group B", "Gruppe B"),
        ["两组条件不匹配"] = ("Conditions differ", "Bedingungen unterschiedlich"),
        ["发动机映射"] = ("Engine map", "Motorkennfeld"),
        ["制动迁移"] = ("Brake migration", "Bremsmigration"),
        ["后制动偏置"] = ("Rear brake bias", "Bremsanteil hinten"),
        ["轮胎"] = ("Tires", "Reifen"),
        ["左前"] = ("FL", "VL"),
        ["右前"] = ("FR", "VR"),
        ["左后"] = ("RL", "HL"),
        ["右后"] = ("RR", "HR"),
    };

    // Match only complete phrases. Numbers and units come from the same
    // measurements shown by the Chinese UI and never need to be parsed.
    private sealed record ReviewTemplate(string Source, string English, string German)
    {
        internal Regex Pattern { get; } = new(@"\A" + Source + @"\z",
            RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    }

    private static readonly ReviewTemplate[] ReviewTemplates =
    [
        new(@"(ABS|TC|左前|右前|左后|右后|前轴|后轴) ([\p{IsCJKUnifiedIdeographs}]+)", "{0} {1}", "{0} {1}"),
        new(@"只对照已确认可用的耐久配方 (.+)。", "Test only the confirmed longer-lasting compound {0}.",
            "Nur die bestätigte haltbarere Mischung {0} testen."),
        new(@"介入时最大纵向胎面滑速与车速之比均值为 ([\d.,]+)%，直线参考为 ([\d.,]+)%。",
            "Mean maximum longitudinal tread slip speed relative to car speed during intervention · {0}%, straight reference {1}%.",
            "Mittlere maximale Längsgleitgeschwindigkeit relativ zum Fahrtempo beim Eingriff · {0} %, Referenz auf der Geraden {1} %."),
        new(@"(左前|右前|左后|右后|前轴两轮|后轴两轮)热压持续(高于|低于)目标",
            "{0} hot pressure consistently {1} target", "{0} · Warmdruck wiederholt {1} dem Ziel"),
        new(@"(左前|右前|左后|右后)热压均值 ([\d.,]+) kPa，确认的目标为 ([\d.,]+)–([\d.,]+) kPa。",
            "{0} mean hot pressure {1} kPa, confirmed target {2}–{3} kPa.",
            "{0} · Warmdruck im Mittel {1} kPa, bestätigtes Ziel {2}–{3} kPa."),
        new(@"只将(左前|右前|左后|右后|前轴两轮|后轴两轮)冷压(提高|降低)一个可用档位。",
            "Test one available step only · {1} cold pressure at {0}.", "Nur den Kaltdruck {0} um eine verfügbare Stufe {1}."),
        new(@"(左前|右前|左后|右后)悬挂受力占比反复偏低",
            "{0} suspension force share repeatedly low", "{0} · Wiederholt geringer Anteil der Federungskraft"),
        new(@"该轮占同轴悬挂受力的 ([\d.,]+)%，另一轴同侧占 ([\d.,]+)%。",
            "This wheel carries {0}% of axle suspension force. On the same side of the other axle the share is {1}%.",
            "Anteil des Rads an der Federungskraft seiner Achse {0} %, auf derselben Seite der anderen Achse {1} %."),
        new(@"(前轴|后轴)动态车高反复偏低",
            "{0} dynamic ride height repeatedly low", "{0} · Wiederholt geringe dynamische Fahrhöhe"),
        new(@"左右车高均值 ([\d.,]+) mm，直线参考 ([\d.,]+) mm，悬挂压缩同步增加。",
            "Mean ride height across both sides {0} mm, straight reference {1} mm. Suspension compression also rose.",
            "Mittlere Fahrhöhe beider Seiten {0} mm, Referenz auf der Geraden {1} mm. Die Einfederung nahm ebenfalls zu."),
        new(@"(前轴|后轴)高速弯横向滑速反复偏大",
            "{0} lateral slip repeatedly high in a fast turn", "{0} · Wiederholt hohe seitliche Gleitgeschwindigkeit in schneller Kurve"),
        new(@"按车速归一的两轴横向滑速差为 ([-\d.,]+) 个百分点（([\d.,]+) km/h），同向相近侧向加速度的参考为 ([-\d.,]+) 个百分点（([\d.,]+) km/h）。",
            "Axle lateral slip speed gap relative to car speed · {0} pp at {1} km/h. Same turn direction and similar lateral acceleration · {2} pp at {3} km/h.",
            "Seitliche Gleitdifferenz der Achsen relativ zum Fahrtempo · {0} Prozentpunkte bei {1} km/h. Gleiche Kurvenrichtung und ähnliche Querbeschleunigung · {2} Prozentpunkte bei {3} km/h."),
        new(@"前后四分之一圈的平均磨耗读数相差 ([\d.,]+) 个百分点，末圈比首圈慢 ([\d.,]+) s。",
            "First vs last lap quarter · mean wear reading differs by {0} pp. The final lap was {1} s slower than the first.",
            "Erstes und letztes Rundenviertel · Verschleißwerte im Mittel um {0} Prozentpunkte verschieden. Letzte Runde {1} s langsamer als die erste."),
        new(@"(.+)，近期有效圈暂时无法合并比较。(.*)", "{0}. Recent valid laps cannot be compared together. {1}",
            "{0}. Die letzten gültigen Runden lassen sich nicht gemeinsam vergleichen. {1}"),
        new(@"(开启 LMU 实时采集。)(.+)", "{0} {1}", "{0} {1}"),
        new(@"已打开 (.+)，(\d+) 个有效完整圈。", "Opened {0} · Complete valid laps {1}.", "{0} geöffnet · Vollständige gültige Runden {1}."),
        new(@"已载入记录：([^。]+)。(.+)", "Opened {0}. {1}", "{0} geöffnet. {1}"),
        new(@"(.+。) (未发现非空 LMU DuckDB 遥测。)", "{0} {1}", "{0} {1}"),
        new(@"记录标签为 (.+)，完整圈轨迹匹配 (.+)。",
            "Session label · {0}. Complete laps match {1}.", "Sitzungsname · {0}. Vollständige Runden passen zu {1}."),
        new(@"已导入 LMU 遥测：(.+) 个对齐样本；完整保留 (\d+) 个原生通道/事件表、(.+) 行。(.*)",
            "Imported {0} aligned samples. Preserved {1} native channel/event tables with {2} rows. {3}",
            "{0} Messwerte importiert. {1} Kanal-/Ereignistabellen mit {2} Zeilen erhalten. {3}"),
        new(@"完整保留 LMU DuckDB 中发现的 (\d+) 张原生表、(.+) 行数据（遥测通道、事件和 metadata）；游戏未写入数据库或在 config.json 中关闭的通道无法从该记录恢复。原始表按来源列顺序保存，数值采用不变区域格式，事件表保留原始时间列。",
            "Archived {0} native LMU DuckDB tables and {1} rows, including metadata. Disabled or missing channels cannot be recovered. Original column order and event timestamps are preserved. Numbers use invariant formatting.",
            "{0} LMU-DuckDB-Tabellen und {1} Zeilen samt Metadaten archiviert. Fehlende oder deaktivierte Kanäle lassen sich nicht wiederherstellen. Spaltenfolge und Ereigniszeiten bleiben erhalten. Zahlen im neutralen Format."),
        new(@"降水概率 (.+)", "Rain {0}", "Regen {0}"),
        new(@"恢复临时记录 \((\d+)\)", "Recover ({0})", "Wiederherstellen ({0})"),
        new(@"(.+。) 原始游戏数据已完整归档：(\d+) 个遥测/事件表，(.+) 行。([^。]+)。(.+)",
            "{0} Archived raw data · {1} telemetry/event tables, {2} rows. {3} {4}",
            "{0} Rohdaten archiviert · {1} Telemetrie-/Ereignistabellen, {2} Zeilen. {3} {4}"),
        new(@"从原生车辆设置元数据读取 (\d+) 个 VM_/WM_ 调校字段；ApexTrace 不修改游戏调教文件。",
            "Read {0} VM_/WM_ fields from setup metadata. ApexTrace leaves game files unchanged.",
            "{0} VM_/WM_-Felder aus Setup-Metadaten gelesen. ApexTrace lässt die Spieldateien unverändert."),
        new(@"本次记录包含：(.+) 等（共 (\d+) 个表）", "Recorded tables ({1} total) · {0} …", "Tabellen ({1} insgesamt) · {0} …"),
        new(@"本次记录包含：(.+)", "Recorded tables · {0}.", "Tabellen · {0}."),
        new(@"config.json 中启用但本记录缺失的通道：([^。]+)。(.+)",
            "Enabled in config.json but missing from this recording · Channels {0}. {1}",
            "In config.json aktiviert, aber in der Aufnahme fehlend · Kanäle {0}. {1}"),
        new(@"config.json 中启用但本记录缺失的事件：([^。]+)。(.+)",
            "Enabled in config.json but missing from this recording · Events {0}. {1}",
            "In config.json aktiviert, aber in der Aufnahme fehlend · Ereignisse {0}. {1}"),
        new(@"(.+) 等（(\d+) 个）", "{0} … ({1} total)", "{0} … ({1} insgesamt)"),
        new(@"读取同目录 config.json 失败（(.+)）；游戏未写入原始记录的数据不能事后恢复。",
            "Could not read config.json ({0}). Unrecorded data cannot be recovered.",
            "config.json nicht lesbar ({0}). Fehlende Daten sind nicht wiederherstellbar."),
        new(@"有 (\d+) 项重复现象可复核", "Recurring patterns to review · {0}", "Wiederkehrende Muster · {0}"),
        new(@"至少各选 3 个有效圈。A 还差 (\d+) 圈，B 还差 (\d+) 圈。",
            "Select at least 3 valid laps per group. Still needed in A · {0}, B · {1}.",
            "Mindestens 3 gültige Runden je Gruppe wählen. Es fehlen in A · {0}, B · {1}."),
        new(@"(#\d+) (残圈|计时冲突|进出站|未计时|无效)", "{0} {1}", "{0} {1}"),
        new(@"油量 (.+) L", "Fuel {0} L", "Kraftstoff {0} L"),
        new(@"赛道 (.+) °C", "Track {0} °C", "Strecke {0} °C"),
        new(@"介入 ([\d.,]+)%", "Active {0}%", "Aktiv {0} %"),
        new(@"驾驶段 (\d+)", "Stint {0}", "Stint {0}"),
        new(@"圈 (\d+(?:、\d+)+)", "Laps {0}", "Runden {0}"),
        new(@"(\d+/\d+) 圈复现", "Repeated on {0} laps", "In {0} Runden aufgetreten"),
        new(@"(\d+) 圈满足(刹车 ≥15%|油门 ≥65%、刹车 <5%)的时长共 ([\d.,]+) s，(TC|ABS) 介入 ([\d.,]+) s。",
            "{0} laps · {1} for {2} s in total. {3} active for {4} s.",
            "{0} Runden · {1} für insgesamt {2} s. {3} für {4} s aktiv."),
        new(@"各圈该阶段平均(刹车|油门)开度相差 ([\d.,]+) 个百分点，平均车速相差 ([\d.,]+) km/h。",
            "Spread of lap averages in this phase · {0} {1} percentage points, speed {2} km/h.",
            "Spannweite der Rundenmittel in dieser Phase · {0} {1} Prozentpunkte, Tempo {2} km/h."),
        new(@"(左前|右前|左后|右后)轮胎面中部重复(偏热|偏冷)",
            "{0} tread center repeatedly {1}", "{0} · Laufflächenmitte wiederholt {1}"),
        new(@"转向区间累计 ([\d.,]+) s。(左前|右前|左后|右后)轮行驶胎压均值 ([\d.,]+) kPa。",
            "{0} s of cornering. Mean running pressure at {1} was {2} kPa.",
            "{0} s Kurvenfahrt. Mittlerer Reifendruck {1} in Fahrt lag bei {2} kPa."),
        new(@"胎面中部相对两肩均温(偏热|偏冷) ([\d.,]+) °C，和(左前|右前|左后|右后)轮的同一温差平均相差 ([\d.,]+) °C。",
            "Center {1} °C {0} than the shoulder average. This gap differed from {2} by {3} °C on average.",
            "Mitte {1} °C {0} als der Schultermittelwert. Diese Differenz wich von {2} im Mittel um {3} °C ab."),
        new(@"若暖胎后热压也(高于|低于)该轮目标范围且车库允许，仅试验(降低|提高)(左前|右前|左后|右后)轮冷态胎压。目标未知或固定设置时保持原值。",
            "If hot pressure also stays {0} target after warm-up, {1} only the {2} cold pressure if adjustable. Keep it unchanged if the target is unknown or the setup is fixed.",
            "Liegt der Warmdruck nach dem Aufwärmen ebenfalls {0} dem Zielbereich, nur den Kaltdruck {2} testweise {1}, falls einstellbar. Bei unbekanntem Ziel oder festem Setup unverändert lassen."),
        new(@"(发动机映射|制动迁移|前防倾杆|后防倾杆|后制动偏置|轮胎配方)  (.+ → .+)", "{0}  {1}", "{0}  {1}"),
        new(@"跨车型调校目录项；当前会话有 (\d+) 个完整有效圈。",
            "General setup guide · Complete valid laps this session · {0}",
            "Allgemeiner Setup-Leitfaden · Vollständige gültige Runden dieser Sitzung · {0}"),
        new(@"(.+)：条件式调校建议", "{0} · Conditional guidance", "{0} · Hinweise nach Symptomen"),
        new(@"同段另有 (\d+) 圈可复核，(\d+) 圈比参考慢至少 0.05 s。",
            "{1} of {0} other laps lost at least 0.05 s here.", "{1} von {0} weiteren Runden verloren hier mindestens 0,05 s."),
        new(@"变化最大  (.+)", "Largest shift  {0}", "Größte Änderung  {0}"),
        new(@"后续 (.+)", "Next {0}", "Weitere {0}"),
        new(@"左 ([\d.,]+) m", "L {0} m", "L {0} m"),
        new(@"右 ([\d.,]+) m", "R {0} m", "R {0} m"),
        new(@"实走长度差 (.+)   ·   可配对 (.+)", "Path Δ {0}   ·   Matched {1}", "Weg Δ {0}   ·   Zuordnung {1}"),
        new(@"↻  恢复临时记录 \((\d+)\)", "↻  Recover sessions ({0})", "↻  Aufnahmen retten ({0})")
    ];

    private static string? TranslateReview(string text)
    {
        if (text.Contains("   /   ", StringComparison.Ordinal))
            return string.Join("   /   ", text.Split("   /   ").Select(Translate));
        foreach (var template in ReviewTemplates)
        {
            var match = template.Pattern.Match(text);
            if (!match.Success) continue;
            var values = new object[match.Groups.Count - 1];
            for (var i = 0; i < values.Length; i++)
            {
                var source = match.Groups[i + 1].Value;
                values[i] = Translate(source).Replace("、", ", ");
            }
            return string.Format(IsGerman ? template.German : template.English, values);
        }
        return null;
    }
}
