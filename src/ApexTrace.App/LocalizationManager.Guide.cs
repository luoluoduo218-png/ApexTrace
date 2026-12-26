namespace ApexTrace.App;

public static partial class LocalizationManager
{
    private static readonly Dictionary<string, (string English, string German)> GuideLabels = new(StringComparer.Ordinal)
    {
        ["当前值和此车型/赛事是否开放该项目，需以车库设置页或已解析的设置文件确认；本条不假定该项可调。"] =
            ("Verify the current value and availability for this car and event in the garage or setup file.",
             "Aktuellen Wert und Verfügbarkeit für Auto und Event in der Garage oder Setup-Datei prüfen."),
        ["一次只改这一项。保持轮胎、燃油、天气和驾驶方式接近，基线和改动后各完成至少 3 个有效圈。"] =
            ("Change only this setting. Match tires, fuel, weather and driving style. Complete at least 3 valid laps each before and after the change.",
             "Nur diese Einstellung ändern. Reifen, Kraftstoff, Wetter und Fahrweise möglichst gleich halten. Vor und nach der Änderung jeweils mindestens 3 gültige Runden fahren."),
        ["若对应现象、圈时或轮胎及刹车状态变差，恢复基线。固定设置或车型不提供此项时跳过。"] =
            ("Revert to the baseline if the symptom, lap times, tires or brakes get worse. Skip fixed or unavailable settings.",
             "Bei stärkerem Symptom, schlechteren Rundenzeiten oder schlechterem Reifen- oder Bremszustand die Basis wiederherstellen. Feste oder nicht verfügbare Einstellungen überspringen."),
        ["前轮胎压"] = ("Front tire pressure", "Reifendruck vorn"),
        ["若热态胎面中部持续比两肩热至少 2°C，冷态胎压降低最小一档；若两肩持续更热至少 2°C，则提高最小一档。"] =
            ("If the warm tread center stays at least 2 °C hotter than both shoulders, lower cold pressure by the smallest step. If both shoulders stay at least 2 °C hotter, raise cold pressure by the smallest step.",
             "Bleibt die warme Laufflächenmitte mindestens 2 °C wärmer als beide Schultern, den Kaltdruck um die kleinste Stufe senken. Sind beide Schultern dauerhaft mindestens 2 °C wärmer, den Kaltdruck um die kleinste Stufe erhöhen."),
        ["后轮胎压"] = ("Rear tire pressure", "Reifendruck hinten"),
        ["若出弯牵引差且后胎热态胎压/温度偏高，后胎冷态胎压降低最小一档；若后胎温度迟迟上不来且压力偏低，则提高最小一档。"] =
            ("For poor exit traction and high rear pressure or temperature when warm, lower rear cold pressure by the smallest step. If rear tires warm slowly and pressure stays low, raise it by the smallest step.",
             "Bei schlechter Traktion am Ausgang und hohem Warmdruck oder hoher Temperatur hinten den Kaltdruck um die kleinste Stufe senken. Bei langsamer Erwärmung und niedrigem Druck um die kleinste Stufe erhöhen."),
        ["轮胎配方"] = ("Tire compound", "Reifenmischung"),
        ["若长距离中磨耗或温度失控，换用更耐久/更适合温度窗口的配方；若温度稳定且抓地不足，再比较更软配方。雨量或赛规不允许时不要更换。"] =
            ("For excessive wear or unstable temperatures over a stint, choose a more durable compound or a better temperature range. If temperatures are stable but grip is low, compare a softer compound. Observe rain conditions and event rules.",
             "Bei hohem Verschleiß oder instabiler Temperatur im Stint eine haltbarere Mischung oder ein passenderes Temperaturfenster wählen. Bei stabiler Temperatur und wenig Grip eine weichere Mischung testen. Regen und Reglement beachten."),
        ["前轮外倾角"] = ("Front camber", "Sturz vorn"),
        ["若前胎外侧持续比内侧热、弯中前端抓地不足，增加负外倾一小档；若内侧过热/直线制动抓地差，则减小负外倾。"] =
            ("If the outside edge stays hotter than the inside and front grip is low mid-corner, add one small step of negative camber. If the inside overheats or straight-line braking suffers, reduce negative camber.",
             "Bleibt die Außenseite wärmer als die Innenseite und fehlt vorn Grip in der Kurvenmitte, den negativen Sturz leicht vergrößern. Bei überhitzter Innenseite oder schlechtem Bremsgrip geradeaus den negativen Sturz verringern."),
        ["后轮外倾角"] = ("Rear camber", "Sturz hinten"),
        ["若后胎外侧持续偏热且弯中后轴支撑不足，增加负外倾一小档；若出弯牵引差或内侧过热，则减小负外倾。"] =
            ("If the outer edge stays hot and the rear lacks mid-corner support, add one small step of negative camber. For poor exit traction or overheating inside edges, reduce negative camber.",
             "Bei dauerhaft heißer Außenseite und zu wenig Halt hinten in der Kurvenmitte den negativen Sturz leicht vergrößern. Bei schlechter Traktion am Ausgang oder überhitzter Innenseite den negativen Sturz verringern."),
        ["前轮前束"] = ("Front toe", "Spur vorn"),
        ["若入弯响应迟钝且直线稳定有余量，增加前束外展一小档；若直线发飘、轮胎温度/磨耗偏高，则减少外展或增加微量内束。"] =
            ("If turn-in is sluggish and the car is stable on straights, add one step of toe-out. If it wanders or tire temperatures or wear rise, reduce toe-out or add a little toe-in.",
             "Bei trägem Einlenken und stabilem Geradeauslauf die Nachspur eine Stufe erhöhen. Bei unruhigem Geradeauslauf, hoher Temperatur oder Verschleiß die Nachspur verringern oder etwas Vorspur einstellen."),
        ["后轮前束"] = ("Rear toe", "Spur hinten"),
        ["若出弯后轴不稳，增加后轮内束一小档；若后轴稳定但直线拖速或轮胎磨耗偏高，减少内束一小档。"] =
            ("For instability on exit, add one step of rear toe-in. With a stable rear but poor straight-line speed or high tire wear, reduce toe-in one step.",
             "Bei instabilem Heck am Ausgang die Vorspur hinten eine Stufe erhöhen. Bei stabilem Heck und geringer Endgeschwindigkeit oder hohem Verschleiß die Vorspur eine Stufe senken."),
        ["主销后倾角（Caster，若可调）"] = ("Caster (if adjustable)", "Nachlauf (falls einstellbar)"),
        ["若方向回正和直线稳定不足，增加后倾一小档；若低速转向过重或方向回馈过强，减少一小档。"] =
            ("If steering self-centering or straight-line stability is weak, increase caster one step. If low-speed steering or feedback is too heavy, decrease it one step.",
             "Bei schwacher Lenkrückstellung oder mangelndem Geradeauslauf den Nachlauf eine Stufe erhöhen. Bei schwergängiger Lenkung im Langsamfahren oder zu starker Rückmeldung eine Stufe senken."),
        ["前弹簧刚度"] = ("Front spring rate", "Federrate vorn"),
        ["若中弯持续转向不足且路面平顺，软化前弹簧一小档；若刹车点头/车高变化过大或气动平台不稳，则加硬一小档。"] =
            ("For persistent mid-corner understeer on a smooth surface, soften the front springs one step. For excessive brake dive, ride-height changes or aero instability, stiffen one step.",
             "Bei anhaltendem Untersteuern in der Kurvenmitte auf ebener Strecke vorn eine Stufe weicher wählen. Bei starkem Bremsnicken, großen Höhenänderungen oder instabiler Aerodynamik eine Stufe härter wählen."),
        ["后弹簧刚度"] = ("Rear spring rate", "Federrate hinten"),
        ["若出弯牵引不足且路面颠簸，软化后弹簧一小档；若后部下沉、触底或高速平台不稳，则加硬一小档。"] =
            ("For poor exit traction on bumpy surfaces, soften the rear springs one step. For rear squat, bottoming or high-speed instability, stiffen one step.",
             "Bei geringer Traktion am Ausgang auf unebener Strecke hinten eine Stufe weicher wählen. Bei starkem Absinken, Durchschlagen oder Instabilität bei hohem Tempo eine Stufe härter wählen."),
        ["前辅助弹簧"] = ("Front helper spring", "Hilfsfeder vorn"),
        ["若前悬初段支撑不足且行程使用过多，增加辅助弹簧一小档；若小颠簸抓地差、初段过硬，则减小一小档。"] =
            ("If the front lacks initial support and uses too much travel, stiffen the helper spring one step. If the initial response is harsh and grip is poor on small bumps, soften it one step.",
             "Bei zu wenig Anfangsstützung und hohem Federwegverbrauch die Hilfsfeder vorn eine Stufe härter wählen. Bei hartem Ansprechen und wenig Grip auf kleinen Wellen eine Stufe weicher wählen."),
        ["后辅助弹簧"] = ("Rear helper spring", "Hilfsfeder hinten"),
        ["若后悬初段下沉明显，增加辅助弹簧一小档；若出弯经过小颠簸时后轮跳动/失去牵引，则减小一小档。"] =
            ("For excessive initial rear squat, stiffen the helper spring one step. If the rear skips or loses traction over small bumps on exit, soften it one step.",
             "Bei starkem anfänglichem Absinken die Hilfsfeder hinten eine Stufe härter wählen. Bei springenden Hinterrädern oder Traktionsverlust auf kleinen Wellen am Ausgang eine Stufe weicher wählen."),
        ["前 bump stop / packer"] = ("Front bump stop / packer", "Anschlag / Packer vorn"),
        ["若前悬高速压缩反复触底，增加 packer 一小档；若压路肩过硬或前轮跳起，则减少一小档。"] =
            ("If the front repeatedly bottoms out in fast compressions, add one step of packer. If kerbs feel harsh or lift the front wheels, remove one step.",
             "Schlägt die Front bei schnellen Einfederungen wiederholt durch, vorn eine Packerstufe hinzufügen. Bei harten Randsteinstößen oder abhebenden Vorderrädern eine Stufe entfernen."),
        ["后 bump stop / packer"] = ("Rear bump stop / packer", "Anschlag / Packer hinten"),
        ["若后悬高速压缩触底或气动平台突然失稳，增加 packer 一小档；若后轮过路肩弹跳，则减少一小档。"] =
            ("If fast compressions cause rear bottoming or sudden aero instability, add one step of packer. If the rear bounces over kerbs, remove one step.",
             "Bei Durchschlagen hinten oder plötzlicher aerodynamischer Instabilität beim schnellen Einfedern eine Packerstufe hinzufügen. Bei springendem Heck über Randsteine eine Stufe entfernen."),
        ["前车高"] = ("Front ride height", "Bodenfreiheit vorn"),
        ["若前部高速触底或压路肩碰底，升高前车高一小档；若没有触底且需要气动效率，可降低一小档并检查全速域稳定性。"] =
            ("If the front bottoms out at speed or on kerbs, raise it one step. If there is clearance and more aero efficiency is needed, lower one step and check stability at all speeds.",
             "Setzt die Front bei hohem Tempo oder auf Randsteinen auf, eine Stufe anheben. Bei genügend Bodenfreiheit und Bedarf an aerodynamischer Effizienz eine Stufe absenken und Stabilität bei jedem Tempo prüfen."),
        ["后车高 / rake"] = ("Rear ride height / rake", "Bodenfreiheit hinten / Rake"),
        ["若高速入弯转向不足且后轴稳定，略升后车高增加 rake；若高速后轴发飘/过度转向，降低后车高一小档。"] =
            ("For high-speed entry understeer with a stable rear, raise the rear slightly to increase rake. If the rear feels light or oversteers at speed, lower it one step.",
             "Bei Untersteuern am Eingang schneller Kurven und stabilem Heck dieses leicht anheben, um die Anstellung zu erhöhen. Bei leichtem oder übersteuerndem Heck eine Stufe absenken."),
        ["前防倾杆"] = ("Front anti-roll bar", "Stabilisator vorn"),
        ["若中弯转向不足且前轮抓地先饱和，软化前防倾杆一小档；若后轴太活跃、需要增加前轴相对支撑，则加硬一小档。"] =
            ("For mid-corner understeer when the front runs out of grip first, soften the front bar one step. If the rear rotates too freely and the front needs more relative support, stiffen it one step.",
             "Bei Untersteuern in der Kurvenmitte und zuerst nachlassendem Grip vorn den vorderen Stabilisator eine Stufe weicher wählen. Bei zu beweglichem Heck und fehlender Abstützung vorn eine Stufe härter wählen."),
        ["后防倾杆"] = ("Rear anti-roll bar", "Stabilisator hinten"),
        ["若中弯/出弯过度转向或内侧后轮空转，软化后防倾杆一小档；若中弯转向不足且后轴抓地富余，则加硬一小档。"] =
            ("For oversteer mid-corner or on exit, or inside rear wheelspin, soften the rear bar one step. If the car understeers mid-corner with rear grip to spare, stiffen it one step.",
             "Bei Übersteuern in der Kurvenmitte oder am Ausgang oder bei Schlupf am kurveninneren Hinterrad den hinteren Stabilisator eine Stufe weicher wählen. Bei Untersteuern mit Gripreserven hinten eine Stufe härter wählen."),
        ["前慢速压缩阻尼"] = ("Front slow bump", "Druckstufe vorn (langsam)"),
        ["若刹车时前部下沉过快/过多，增加慢压一小档；若转向压缩时前轮缺乏贴地性，则降低一小档。"] =
            ("If the front dives too fast or too far under braking, add one step of slow bump. If front contact suffers as the suspension compresses into a turn, reduce it one step.",
             "Taucht die Front beim Bremsen zu schnell oder tief ein, die langsame Druckstufe um eine Stufe erhöhen. Bei schlechtem Bodenkontakt beim Einlenken eine Stufe senken."),
        ["前慢速回弹阻尼"] = ("Front slow rebound", "Zugstufe vorn (langsam)"),
        ["若刹车后前悬回弹过快、车身二次晃动，增加慢回弹一小档；若连续弯/颠簸时前悬回弹跟不上、轮胎失去贴地，则降低一小档。"] =
            ("If the front springs back quickly after braking and the car oscillates, add one step of slow rebound. If the front cannot recover over bumps or successive corners and loses contact, reduce it one step.",
             "Bei schnellem Ausfedern nach dem Bremsen und Nachschwingen die langsame Zugstufe vorn um eine Stufe erhöhen. Bei zu langsamem Ausfedern und Kontaktverlust auf Wellen oder in Kurvenfolgen eine Stufe senken."),
        ["前快速压缩阻尼"] = ("Front fast bump", "Druckstufe vorn (schnell)"),
        ["若前轮过路肩尖锐冲击后跳开，降低快压一小档；若悬挂压缩到底且支撑不足，在确认弹簧/车高后再增加一小档。"] =
            ("If the front skips on sharp kerb impacts, reduce fast bump one step. If it bottoms out and lacks support, check springs and ride height before increasing one step.",
             "Springt die Front bei harten Randsteinstößen, die schnelle Druckstufe vorn um eine Stufe senken. Bei Durchschlagen und zu wenig Abstützung erst Federn und Bodenfreiheit prüfen, dann eine Stufe erhöhen."),
        ["前快速回弹阻尼"] = ("Front fast rebound", "Zugstufe vorn (schnell)"),
        ["若前轮过路肩后回弹弹跳，增加快回弹一小档；若前轮悬空后迟迟不落地/连续颠簸抓地差，降低一小档。"] =
            ("Add one step of fast rebound if the front bounces after kerbs. Reduce it one step if front wheels stay airborne too long or lose grip over repeated bumps.",
             "Bei Nachspringen nach Randsteinen die schnelle Zugstufe vorn um eine Stufe erhöhen. Bei zu langem Abheben oder Gripverlust auf mehreren Wellen eine Stufe senken."),
        ["后慢速压缩阻尼"] = ("Rear slow bump", "Druckstufe hinten (langsam)"),
        ["若加速时后部下沉过快、姿态变化大，增加慢压一小档；若出弯加载时后轮失去抓地，则降低一小档。"] =
            ("If the rear squats too quickly under acceleration, increase slow bump one step. If the rear loses grip as it loads up on exit, reduce it one step.",
             "Sinkt das Heck beim Beschleunigen zu schnell ab, die langsame Druckstufe hinten um eine Stufe erhöhen. Bei Gripverlust unter Last am Ausgang eine Stufe senken."),
        ["后慢速回弹阻尼"] = ("Rear slow rebound", "Zugstufe hinten (langsam)"),
        ["若后部换向后反复摆动，增加慢回弹一小档；若连续弯后悬压缩累积、后轮贴地变差，则降低一小档。"] =
            ("If the rear oscillates after changing direction, increase slow rebound one step. If it packs down through consecutive corners and loses contact, reduce it one step.",
             "Bei nachpendelndem Heck nach Richtungswechseln die langsame Zugstufe hinten um eine Stufe erhöhen. Bei zunehmender Einfederung und schlechterem Bodenkontakt in Kurvenfolgen eine Stufe senken."),
        ["后快速压缩阻尼"] = ("Rear fast bump", "Druckstufe hinten (schnell)"),
        ["若后轮压路肩冲击后弹开或失去牵引，降低快压一小档；若大压缩时反复触底，先确认行程/packer，再小幅增加。"] =
            ("If kerb impacts kick up the rear or break traction, reduce fast bump one step. For repeated bottoming in heavy compression, check travel and packers before increasing it slightly.",
             "Bei springendem Heck oder Traktionsverlust auf Randsteinen die schnelle Druckstufe hinten um eine Stufe senken. Bei wiederholtem Durchschlagen erst Federweg und Packer prüfen, dann leicht erhöhen."),
        ["后快速回弹阻尼"] = ("Rear fast rebound", "Zugstufe hinten (schnell)"),
        ["若后轮过路肩后连续弹跳，增加快回弹一小档；若后轮回落慢、连续颠簸时悬挂挂住，则降低一小档。"] =
            ("If the rear keeps bouncing after kerbs, increase fast rebound one step. If rear wheels return slowly or the suspension sticks down over repeated bumps, reduce it one step.",
             "Bei Nachspringen des Hecks nach Randsteinen die schnelle Zugstufe hinten um eine Stufe erhöhen. Bei zu langsamem Ausfedern oder Festhängen auf mehreren Wellen eine Stufe senken."),
        ["后翼角度"] = ("Rear wing angle", "Heckflügelwinkel"),
        ["若高速弯后轴不稳/过度转向，增加后翼一小档；若高速稳定有余量但直道极速损失明显，可减少一小档并复核弯速。"] =
            ("For high-speed oversteer or instability, increase rear wing one step. With stability to spare but too little straight-line speed, try one step less and recheck corner speeds.",
             "Bei Übersteuern oder instabilem Heck in schnellen Kurven den Heckflügel eine Stufe steiler stellen. Bei stabiler Lage und fehlender Endgeschwindigkeit eine Stufe flacher testen und Kurventempo prüfen."),
        ["前翼 / 前扩散器 / 前气动配置"] = ("Front wing / diffuser / aero", "Frontflügel / Frontdiffusor / Aero"),
        ["若高速弯持续推头且后轴稳定，增加前部下压力一小档；若高速后轴不稳或前轴过于敏感，减少前部气动负荷。"] =
            ("For persistent high-speed understeer with a stable rear, increase front downforce one step. If the rear is unstable at speed or the front too sensitive, reduce front downforce.",
             "Bei anhaltendem Untersteuern in schnellen Kurven und stabilem Heck den Abtrieb vorn eine Stufe erhöhen. Bei instabilem Heck oder überempfindlicher Front den Abtrieb vorn reduzieren."),
        ["刹车偏置"] = ("Brake bias", "Bremsbalance"),
        ["若前轮先抱死/ABS 集中在前轴，向后移一小档；若后轮先抱死或重刹车尾不稳，向前移一小档。"] =
            ("If the fronts lock first or ABS acts mainly at the front, move bias one step rearward. If the rears lock first or the rear is unstable under hard braking, move it one step forward.",
             "Blockieren die Vorderräder zuerst oder greift ABS vor allem vorn ein, die Balance eine Stufe nach hinten verlegen. Bei zuerst blockierenden Hinterrädern oder instabilem Heck beim starken Bremsen eine Stufe nach vorn verlegen."),
        ["刹车迁移"] = ("Brake migration", "Bremsmigration"),
        ["若重刹初段后轴不稳，增加重刹时向前的迁移；若松刹入弯时推头明显，减少迁移一小档。"] =
            ("If the rear is unstable at the start of heavy braking, increase forward migration under hard braking. If the car understeers as you release the brakes into a corner, reduce migration one step.",
             "Bei instabilem Heck zu Beginn starker Bremsungen die Verlagerung nach vorn bei hohem Bremsdruck verstärken. Bei Untersteuern beim Lösen der Bremse die Migration eine Stufe senken."),
        ["最大制动踏板力"] = ("Maximum brake pedal force", "Maximale Bremspedalkraft"),
        ["若未到踏板行程上限就频繁锁轮/ABS 过度介入，降低最大力或重新校准；若全踏板仍制动力不足且无锁轮，再小幅提高。"] =
            ("For repeated lockups or excessive ABS before full travel, lower maximum force or recalibrate. Increase it slightly only if full pedal gives too little braking without lockup.",
             "Bei häufigem Blockieren oder starkem ABS-Eingriff vor vollem Pedalweg die Maximalkraft senken oder neu kalibrieren. Nur bei zu geringer Bremswirkung mit vollem Pedal ohne Blockieren leicht erhöhen."),
        ["前刹车盘规格"] = ("Front brake disc size", "Bremsscheiben vorn"),
        ["若前刹车长 stint 温度过高/衰退，选更大热容量规格；若冷天始终难以进入工作温度，可选较小规格，需符合车型可选项。"] =
            ("For overheating or fade on long runs, select front discs with more heat capacity. In cold weather, try smaller discs if operating temperature is hard to reach and the car offers them.",
             "Bei Überhitzung oder Fading in langen Stints vorn mehr Wärmekapazität wählen. Bei Kälte und zu niedrigen Betriebstemperaturen kleinere Scheiben testen, falls verfügbar."),
        ["后刹车盘规格"] = ("Rear brake disc size", "Bremsscheiben hinten"),
        ["若后刹车长 stint 温度过高/衰退，选更大热容量规格；若后刹车温度过低，可选较小规格并检查制动平衡。"] =
            ("For overheating or fade on long runs, select rear discs with more heat capacity. If the rear brakes stay too cold, try smaller discs and check brake balance.",
             "Bei Überhitzung oder Fading in langen Stints hinten mehr Wärmekapazität wählen. Bei zu kalten Hinterradbremsen kleinere Scheiben testen und Bremsbalance prüfen."),
        ["前刹车导管"] = ("Front brake ducts", "Bremskühlung vorn"),
        ["若前刹车过热/衰退，开大导管；若刹车偏冷且直线阻力需要降低，可逐步关小，但每段都要检查温度。"] =
            ("Open the front ducts if brakes overheat or fade. If they run cool and drag is a concern, close gradually and check temperatures on every run.",
             "Bei Überhitzung oder Fading die vordere Bremskühlung öffnen. Bei kühlen Bremsen und hohem Luftwiderstand schrittweise schließen und die Temperatur nach jedem Lauf prüfen."),
        ["后刹车导管"] = ("Rear brake ducts", "Bremskühlung hinten"),
        ["若后刹车过热/衰退，开大导管；若温度过低，可关小一档；若刹车温度已稳定且不需要冷却，逐步关小可减少阻力。"] =
            ("Open the rear ducts for overheating or fade. If too cold, close one step. With stable temperatures and spare cooling capacity, close gradually to reduce drag.",
             "Bei Überhitzung oder Fading die hintere Bremskühlung öffnen. Bei zu niedriger Temperatur eine Stufe schließen. Bei stabiler Temperatur und Kühlreserven schrittweise schließen, um Luftwiderstand zu senken."),
        ["刹车皮配方（若可选）"] = ("Brake pad compound (if available)", "Bremsbelag (falls wählbar)"),
        ["若长距离温度高且磨耗/衰退明显，换耐高温耐久配方；若冷态初段制动力不足，选更适合低温的配方并验证锁轮风险。"] =
            ("For high temperatures and heavy wear or fade over a stint, try durable high-temperature pads. For weak initial bite when cold, use a lower-temperature compound and check lockup risk.",
             "Bei hoher Temperatur und starkem Verschleiß oder Fading im Stint haltbare, hitzefeste Beläge testen. Bei schwacher Kaltwirkung eine für niedrigere Temperaturen geeignete Mischung wählen und Blockierneigung prüfen."),
        ["差速器预载"] = ("Differential preload", "Differenzialvorspannung"),
        ["若慢弯入弯/松油时后轴过度旋转，增加预载一小档；若入弯推头、需要更多后轴旋转，则降低一小档。"] =
            ("If the rear rotates too much on entry or lift-off in slow turns, raise preload one step. For entry understeer and too little rotation, lower it one step.",
             "Dreht das Heck in langsamen Kurven beim Einlenken oder Gaswegnehmen zu stark ein, die Vorspannung eine Stufe erhöhen. Bei Untersteuern und zu wenig Rotation eine Stufe senken."),
        ["差速器动力侧/滑行侧（若可调）"] = ("Differential lock on power / coast (if adjustable)", "Differenzialsperre Zug / Schub (falls einstellbar)"),
        ["若油门下后轮空转/单轮打滑，增加动力侧锁止；若松油或制动入弯时后轴拖拽/推头，减少滑行侧锁止。每次只改一个侧向参数。"] =
            ("For wheelspin under power, try more power locking. If the rear drags or the car understeers on lift-off or braking into a turn, reduce coast locking. Change only one side at a time.",
             "Bei durchdrehenden Rädern unter Last die Zugsperre erhöhen. Bei schleppendem Heck oder Untersteuern beim Gaswegnehmen oder Anbremsen die Schubsperre verringern. Nur eine Seite je Test ändern."),
        ["齿比方案 / 主减速比"] = ("Gear set / final drive", "Getriebe / Achsübersetzung"),
        ["若长直道提前撞转速限制且仍有赛道距离，改长一档；若到制动点仍未用满最高挡且加速迟缓，改短一档。"] =
            ("If the car reaches the limiter early on long straights, go one step longer. If acceleration is sluggish and top gear is underused by the braking point, go one step shorter.",
             "Wird auf langen Geraden früh der Begrenzer erreicht, eine Stufe länger übersetzen. Bei träger Beschleunigung und Reserven im höchsten Gang am Bremspunkt eine Stufe kürzer wählen."),
        ["单挡齿比（若可分别调整）"] = ("Individual gear ratio (if adjustable)", "Einzelne Gangstufe (falls einstellbar)"),
        ["按该挡的使用区间调：若换挡后转速掉出有效动力区，缩短该挡；若该挡很快撞限转且仍需加速，拉长该挡。"] =
            ("Shorten a gear if revs drop below the power band after shifting into it. Lengthen it if it reaches the limiter while still accelerating.",
             "Den Gang kürzer übersetzen, wenn die Drehzahl nach dem Schalten unter den nutzbaren Bereich fällt. Länger übersetzen, wenn der Begrenzer beim Beschleunigen zu früh einsetzt."),
        ["TC 介入阈值"] = ("TC intervention threshold", "TC-Eingriffsschwelle"),
        ["若出弯空转反复出现且车手无法稳定修正，提高 TC 介入强度/降低允许打滑；若抓地稳定但 TC 过早介入，可反向调一档。"] =
            ("If wheelspin on exit recurs and the driver cannot correct it consistently, increase TC intervention or reduce allowed slip. If grip is stable and TC cuts in early, try one step in the opposite direction.",
             "Bei wiederholtem, schwer kontrollierbarem Schlupf am Ausgang die TC stärker eingreifen lassen oder weniger Schlupf zulassen. Bei stabilem Grip und zu frühem Eingriff eine Stufe in Gegenrichtung testen."),
        ["TC Power Cut"] = ("TC Power Cut", "TC-Leistungsreduzierung"),
        ["若 TC 介入时动力被切得过多、出弯加速中断，降低 Cut；若空转仍持续且后轴难以控制，提高 Cut。"] =
            ("If TC cuts too much power and interrupts acceleration on exit, reduce the cut. Increase it if wheelspin persists and the rear is difficult to control.",
             "Bei starker Unterbrechung der Beschleunigung am Ausgang die TC-Leistungsreduzierung verringern. Bei anhaltendem Schlupf und schwer kontrollierbarem Heck erhöhen."),
        ["TC Slip Angle"] = ("TC Slip Angle", "TC-Schräglaufwinkel"),
        ["若允许车尾横滑过多才介入、出弯摆动明显，降低允许 Slip Angle；若系统限制正常旋转/过早干预，提高一档。"] =
            ("If the rear swings wide before TC intervenes, lower the allowed slip angle. If TC limits normal rotation or intervenes too early, raise it one step.",
             "Bei stark ausbrechendem Heck vor dem TC-Eingriff den zulässigen Schräglaufwinkel senken. Bei zu frühem Eingriff oder begrenzter normaler Drehung eine Stufe erhöhen."),
        ["ABS / ABS 映射（可用车型）"] = ("ABS / ABS map (where available)", "ABS / ABS-Kennfeld (falls verfügbar)"),
        ["若重刹仍锁轮或制动不稳，调整到更能控制该锁轮特征的 ABS 映射；若介入过早、制动距离变长，尝试相邻更低干预映射。单独验证，不和刹车偏置同时改。"] =
            ("For lockups or instability under hard braking, try an ABS map better suited to that pattern. If ABS intervenes early and lengthens braking, try the adjacent weaker map. Keep brake bias fixed during the test.",
             "Bei Blockieren oder Instabilität unter starker Bremsung ein dazu passendes ABS-Kennfeld testen. Bei zu frühem Eingriff und längerem Bremsweg das nächstschwächere Kennfeld prüfen. Bremsbalance dabei unverändert lassen."),
        ["转向锁角"] = ("Steering lock", "Lenkeinschlag"),
        ["若发卡弯打满仍转不过去，增加转向锁角一小档；若高速转向过敏/微小输入造成摆动，降低一小档。"] =
            ("If full lock is insufficient in hairpins, increase lock one step. If small inputs make the car twitch at high speed, decrease it one step.",
             "Reicht der volle Lenkeinschlag in Kehren nicht aus, eine Stufe erhöhen. Bei nervösen Reaktionen auf kleine Lenkbewegungen bei hohem Tempo eine Stufe senken."),
        ["转速限制"] = ("Rev limit", "Drehzahlgrenze"),
        ["若直道在制动点前撞限转且车型允许，提高一小档；若换挡策略已在峰值功率后、或耐久/燃油目标要求保守，则降低或保持。"] =
            ("If the limiter cuts in before braking on a straight and the car permits it, raise the limit one step. Keep it or lower it when shifting beyond peak power or prioritizing engine life or fuel use.",
             "Wird auf der Geraden vor dem Bremspunkt der Begrenzer erreicht, die Grenze falls möglich eine Stufe erhöhen. Bei Schalten oberhalb der Leistungsspitze oder Fokus auf Haltbarkeit und Verbrauch beibehalten oder senken."),
        ["引擎混合比 / 动力地图"] = ("Fuel mixture / engine map", "Gemisch / Motorkennfeld"),
        ["若燃油余量不足以完成目标 stint，切到更省油地图；若燃油余量充足且需要直道/加速性能，选择更高功率地图，并检查油耗与温度。"] =
            ("If fuel will not last the planned stint, use a more economical map. With fuel to spare and a need for acceleration or top speed, test a higher-power map and check fuel burn and temperature.",
             "Reicht der Kraftstoff nicht für den Stint, ein sparsameres Kennfeld wählen. Bei genügend Reserve und Bedarf an Beschleunigung oder Höchstgeschwindigkeit mehr Leistung testen und Verbrauch sowie Temperatur prüfen."),
        ["水箱冷却开度"] = ("Radiator opening", "Wasserkühleröffnung"),
        ["若水温持续接近上限，开大冷却；若温度长期偏低且直道阻力优先，逐步关小一档，并在高温/跟车条件复查。"] =
            ("Open cooling if coolant temperature stays near its limit. If it remains low and drag matters, close one step at a time. Check again in hot weather and traffic.",
             "Bei dauerhaft grenzwertiger Kühlmitteltemperatur weiter öffnen. Bei niedriger Temperatur und hohem Luftwiderstand schrittweise schließen. Bei Hitze und im Windschatten erneut prüfen."),
        ["油冷却开度"] = ("Oil cooling opening", "Ölkühleröffnung"),
        ["若油温持续接近上限，开大冷却；若油温稳定偏低且需要降低阻力，逐步关小一档，避免长 stint 超温。"] =
            ("Increase cooling if oil temperature stays near its limit. If it remains low and drag matters, close one step at a time and check for overheating on long runs.",
             "Bei dauerhaft grenzwertiger Öltemperatur weiter öffnen. Bei niedriger Temperatur und hohem Luftwiderstand schrittweise schließen und in langen Stints auf Überhitzung achten."),
        ["混合动力部署 / 电机地图"] = ("Hybrid deployment / motor map", "Hybridleistung / Elektromotorkennfeld"),
        ["若电量能覆盖目标圈/stint且需要加速性能，采用更积极部署；若提前耗尽导致后段掉速，降低部署并把能量留给超车/关键直道。按赛事能量规则执行。"] =
            ("If charge covers the target lap or stint, deploy more for acceleration when needed. If running out early costs time, reduce deployment and save energy for passes or key straights. Follow event energy rules.",
             "Reicht die Ladung für Runde oder Stint, bei Bedarf mehr Energie zum Beschleunigen einsetzen. Bei früher Entladung weniger einsetzen und Energie für Überholmanöver oder wichtige Geraden sparen. Energievorgaben beachten."),
        ["能量回收率 / 再生率"] = ("Energy recovery / regeneration", "Energierückgewinnung"),
        ["若制动区电量回收不足且轮胎/后轴仍稳定，提高回收一档；若重刹时后轴不稳或回收造成入弯扰动，降低一档。"] =
            ("If little energy is recovered under braking and the tires and rear axle remain stable, increase recovery one step. If hard braking destabilizes the rear or recovery disturbs turn-in, reduce it one step.",
             "Bei zu geringer Rückgewinnung und stabilen Reifen und Hinterachse die Rekuperation eine Stufe erhöhen. Bei instabilem Heck unter starker Bremsung oder gestörtem Einlenken eine Stufe senken."),
        ["每 stint 能量额度"] = ("Energy budget per stint", "Energiebudget pro Stint"),
        ["若预计在 stint 结束前能量耗尽，降低单圈部署/重设额度策略；若结束时剩余大量可用能量且规则允许，增加可用额度或部署。遵守赛事上限。"] =
            ("If energy will run out before the end of the stint, reduce use per lap or revise the budget. If much remains at the end, increase deployment or allocation within event limits.",
             "Droht die Energie vor Stintende auszugehen, Verbrauch pro Runde senken oder Budget neu planen. Bei großer Restmenge Einsatz oder Zuteilung im Rahmen des Reglements erhöhen."),
        ["起步燃油量"] = ("Starting fuel", "Startkraftstoffmenge"),
        ["按目标 stint 的实测油耗加安全余量设置；若结束剩油远超余量且可少加油，减少燃油减重；若无法完成目标距离，则增加到足够并计入进站策略。"] =
            ("Use measured consumption for the target stint plus a reserve. If too much remains, reduce fuel where permitted. If the planned distance is out of reach, add enough and account for pit stops.",
             "Gemessenen Stintverbrauch plus Reserve einplanen. Bei großem Überschuss die Menge falls erlaubt reduzieren. Bei zu geringer Reichweite genügend Kraftstoff einplanen und Boxenstopps berücksichtigen."),
        ["转向助力/转向比（若可调）"] = ("Steering assist / ratio (if adjustable)", "Lenkhilfe / Übersetzung (falls einstellbar)"),
        ["若低速弯方向盘负担过重且精度不足，增加助力或改变转向比；若高速小输入过敏，则降低助力/调整转向比，并以车手稳定控制为准。"] =
            ("If heavy steering hurts precision in slow corners, add assistance or change the ratio. If small inputs are too sensitive at speed, reduce assistance or adjust the ratio for consistent control.",
             "Bei schwergängiger, ungenauer Lenkung in langsamen Kurven die Unterstützung erhöhen oder die Übersetzung ändern. Bei zu empfindlicher Lenkung bei hohem Tempo die Unterstützung verringern oder die Übersetzung für sichere Kontrolle anpassen."),
    };
}
