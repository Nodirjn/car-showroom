using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>One HUD string in English and Uzbek (Latin script).</summary>
public readonly struct HudString
{
    public readonly string English;
    public readonly string Uzbek;

    public HudString(string english, string uzbek)
    {
        English = english;
        Uzbek = uzbek;
    }

    public string Get(bool uzbek) => uzbek ? Uzbek : English;
}

/// <summary>A key (or controller button) and what it does, for the hint line and the help overlay.</summary>
public readonly struct HudKey
{
    public readonly HudString Key;
    public readonly HudString Action;

    /// <summary>A key whose label is the same in both languages (a letter, Tab, Esc).</summary>
    public HudKey(string key, string english, string uzbek) : this(key, key, english, uzbek) { }

    public HudKey(string key, string keyUzbek, string english, string uzbek)
    {
        Key = new HudString(key, keyUzbek);
        Action = new HudString(english, uzbek);
    }
}

/// <summary>The Car Explorer HUD's own texts. Node names and descriptions come from the explorer's model.</summary>
public static class CarExplorerHudText
{
    public static readonly HudString Structure = new HudString("STRUCTURE", "TUZILMA");
    public static readonly HudString PartsSuffix = new HudString(" parts", " ta qism");
    public static readonly HudString SystemsSuffix = new HudString(" systems", " ta tizim");
    public static readonly HudString Parts = new HudString("Parts", "Qismlar");
    public static readonly HudString Systems = new HudString("Systems", "Tizimlar");
    public static readonly HudString Material = new HudString("Material", "Material");
    public static readonly HudString Contains = new HudString("Contains", "Tarkibi");
    public static readonly HudString UnitsSuffix = new HudString(" units", " ta bo‘lak");

    public static readonly HudString[] ViewButtons =
    {
        new HudString("Normal", "Oddiy"), new HudString("X-ray", "Rentgen"), new HudString("Explode", "Ajratish")
    };

    public static readonly HudString[] ViewNames =
    {
        new HudString("Normal view", "Oddiy ko‘rinish"), new HudString("X-ray view", "Rentgen ko‘rinishi"),
        new HudString("Exploded view", "Ajratilgan ko‘rinish")
    };

    // Indexed by CarNodeKind.
    public static readonly HudString[] Kinds =
    {
        new HudString("VEHICLE", "AVTOMOBIL"), new HudString("SYSTEM", "TIZIM"), new HudString("ASSEMBLY", "YIG‘MA"),
        new HudString("SUB-ASSEMBLY", "KICHIK YIG‘MA"), new HudString("PART", "QISM")
    };

    public static readonly HudString StatusOut = new HudString("OUT OF THE CAR", "CHIQARILGAN");
    public static readonly HudString StatusApart = new HudString("APART", "AJRATILGAN");
    public static readonly HudString StatusMoving = new HudString("MOVING", "HARAKATDA");
    public static readonly HudString StatusIsolated = new HudString("ISOLATED", "ALOHIDA");
    public static readonly HudString StatusDropped = new HudString("MOVED BY HAND", "QO‘LDA SURILGAN");

    // Indexed by CarExplorerView: the strip's chip with nothing selected (none in the normal view).
    public static readonly HudString[] ViewChips =
    {
        new HudString(string.Empty, string.Empty), new HudString("X-RAY", "RENTGEN"),
        new HudString("EXPLODED VIEW", "AJRATILGAN KO‘RINISH")
    };

    public static readonly HudString TakeOut = new HudString("Take out", "Chiqarish");
    public static readonly HudString Explode = new HudString("Explode", "Ajratish");
    public static readonly HudString Collapse = new HudString("Collapse", "Yig‘ish");
    public static readonly HudString PutBack = new HudString("Put back", "Joyiga qaytarish");
    public static readonly HudString Reset = new HudString("Reset", "Asl holat");
    public static readonly HudString Inspect = new HudString("Inspect", "Yaqindan ko‘rish");
    public static readonly HudString ExitInspect = new HudString("Exit inspect", "Yurishga qaytish");

    // The Adjust page: tiles, sliders and pills, and the strip's Back arrow.
    public static readonly HudString Isolate = new HudString("Isolate", "Alohida ko‘rsatish");
    public static readonly HudString TakeApart = new HudString("Take apart", "Qismlarga ajratish");
    public static readonly HudString PlaceInFront = new HudString("Place in front of me", "Oldimga keltirish");
    public static readonly HudString ReturnParts = new HudString("Return parts", "Qismlarni qaytarish");
    public static readonly HudString Expand = new HudString("Expand", "Yoyish");
    public static readonly HudString Rotate = new HudString("Rotate", "Burish");
    public static readonly HudString Back = new HudString("Back", "Orqaga");
    public static readonly HudString ResetPose = new HudString("Reset pose", "Joylashuvni tiklash");
    public static readonly HudString ResetAll = new HudString("Reset all", "Asl holat");

    public static readonly HudString StructureTab = new HudString("Structure", "Tuzilma");
    public static readonly HudString ExploreChip = new HudString("Click a part to explore", "Qismni bosib o‘rganing");
    public static readonly HudString More = new HudString("More", "Batafsil");
    public static readonly HudString Less = new HudString("Less", "Qisqaroq");

    public static readonly HudString OverviewHint = new HudString(
        "Select a part on the car, or a row in STRUCTURE. Explode takes the selected unit apart one level at a time.",
        "Avtomobildagi qismni yoki TUZILMA ro‘yxatidagi qatorni tanlang. " +
        "Ajratish tanlangan bo‘lakni bosqichma-bosqich ochadi.");

    // Indexed by CarExplorerPanelTab: Adjust, Explore, Engineer, Options.
    public static readonly HudString[] Tabs =
    {
        new HudString("Adjust", "Amallar"), new HudString("Explore", "O‘rganish"),
        new HudString("Engineer", "Muhandis"), new HudString("Options", "Sozlamalar")
    };
    public static readonly HudString About = new HudString("About", "Tavsif");

    public static readonly HudString OverviewHintDesktop = new HudString(
        "Click a part of the car to select it, hold and drag it to move it, or open Structure above. Adjust has " +
        "the tools: explode, X-ray, isolate, take out.",
        "Tanlash uchun avtomobil qismini bosing, ko‘chirish uchun bosib turib suring yoki yuqoridagi Tuzilmani " +
        "oching. Amallar bo‘limida asboblar bor: ajratish, rentgen, alohida ko‘rsatish, chiqarish.");
    public static readonly HudString OverviewHintXr = new HudString(
        "Point at a part of the car and pinch, or pull the trigger, to select it. Structure lists every part. " +
        "Adjust has the tools: explode, X-ray, isolate, take out.",
        "Tanlash uchun avtomobil qismiga qaratib chimdang yoki tetikni bosing. Tuzilmada barcha qismlar bor. " +
        "Amallar bo‘limida asboblar bor: ajratish, rentgen, alohida ko‘rsatish, chiqarish.");

    // The Engineer page: the callouts, the assembly sequence, the section and the estimated data.
    public static readonly HudString Callouts = new HudString("Callouts", "Izohlar");
    public static readonly HudString Assemble = new HudString("Assemble", "Yig‘ib ko‘rsatish");
    public static readonly HudString Disassemble = new HudString("Disassemble", "Ajratib ko‘rsatish");
    public static readonly HudString Section = new HudString("Section", "Kesim");
    public static readonly HudString SectionAt = new HudString("Cut at", "Kesim joyi");
    public static readonly HudString AssemblyCaption = new HudString("ASSEMBLY", "YIG‘ISH");
    public static readonly HudString SectionCaption = new HudString("SECTION", "KESIM");
    public static readonly HudString DataCaption = new HudString("ENGINEERING DATA", "TEXNIK KO‘RSATKICHLAR");
    public static readonly HudString MassCaption = new HudString("Mass", "Massa");
    public static readonly HudString Heaviest = new HudString("Heaviest", "Eng og‘iri");
    public static readonly HudString ShareCaption = new HudString("Share", "Ulushi");
    /// <summary>A part's share of the unit above it: the percentage, then the unit's name.</summary>
    public static readonly HudString ShareFormat = new HudString("{0} of {1}", "{1} massasining {0}");
    public static readonly HudString NotGiven = new HudString("Not given", "Ko‘rsatilmagan");
    public static readonly HudString Measuring = new HudString("measuring...", "o‘lchanmoqda...");
    public static readonly HudString NotDrawn = new HudString("not shown now", "hozir ko‘rinmaydi");
    /// <summary>After a callout's mass when the label stands for several identical parts.</summary>
    public static readonly HudString Each = new HudString(" each", " har biri");
    /// <summary>
    /// The vehicle's estimated mass on the Engineer page: the estimate, then what it counts (the modelled parts
    /// only, without fluids, the battery's charge or paint).
    /// </summary>
    public static readonly HudString VehicleMassFormat =
        new HudString("{0}, modelled parts, dry", "{0}, modeldagi qismlar, quruq");
    /// <summary>A material the estimate assumed (the part names none of its own): the class's name.</summary>
    public static readonly HudString AssumedFormat = new HudString("{0} (assumed)", "{0} (taxminiy)");

    // Indexed by CarExplorerMaterialClass.
    public static readonly HudString[] MaterialClasses =
    {
        new HudString("Unknown material", "Aniqlanmagan material"), new HudString("Steel", "Po‘lat"),
        new HudString("Cast iron", "Cho‘yan"), new HudString("Aluminium", "Alyuminiy"),
        new HudString("Magnesium alloy", "Magniy qotishmasi"), new HudString("Titanium", "Titan"),
        new HudString("Zinc alloy", "Rux qotishmasi"), new HudString("Copper", "Mis"),
        new HudString("Brass or bronze", "Latun yoki bronza"), new HudString("Copper cable", "Mis kabel"),
        new HudString("Rubber", "Rezina"), new HudString("Plastic", "Plastmassa"),
        new HudString("Glass-filled plastic", "Shisha tolali plastmassa"), new HudString("Glass", "Shisha"),
        new HudString("Leather and foam", "Charm va ko‘pik"), new HudString("Textile", "Mato"),
        new HudString("Carbon fibre", "Uglerod tola"), new HudString("Ceramic", "Keramika"),
        new HudString("Filter media", "Filtr materiali")
    };

    /// <summary>
    /// The words of a part's name that tell mirrored or repeated twins apart, any case: the end (front, rear) at 0 and
    /// 1, the side (left, right) at 2 and 3. The callouts drop them to name a group of twins ("Wheel x4"). Each
    /// language's own.
    /// </summary>
    public static readonly string[] SideWordsEnglish = { "front", "rear", "left", "right" };
    public static readonly string[] SideWordsUzbek = { "old", "orqa", "chap", "o‘ng" };
    /// <summary>
    /// The assembly sequence's caption: the stage's number, the number of stages and the stage's name.
    /// </summary>
    public static readonly HudString StageFormat =
        new HudString("Stage {0} of {1}: {2}", "{0}-bosqich ({1} tadan): {2}");
    /// <summary>The caption while no sequence plays: the number of stages.</summary>
    public static readonly HudString StagesIdleFormat = new HudString("{0} stages, from frame to trim",
        "{0} bosqich: ramadan bezaklargacha");

    // Indexed by CarExplorerAssemblyStage.
    public static readonly HudString[] AssemblyStages =
    {
        new HudString("Frame", "Rama"), new HudString("Suspension", "Osma"),
        new HudString("Wheels", "G‘ildiraklar"), new HudString("Powertrain", "Kuch agregati"),
        new HudString("Interior", "Salon"), new HudString("Body", "Kuzov"), new HudString("Glass", "Oynalar"),
        new HudString("Trim", "Bezaklar")
    };

    // Indexed by CarExplorerSectionAxis.
    public static readonly HudString[] SectionAxes =
    {
        new HudString("Length", "Uzunlik"), new HudString("Width", "Kenglik"), new HudString("Height", "Balandlik")
    };

    /// <summary>
    /// An estimated mass as the panel and the callouts show it: "est. 420 g", "est. 12.4 kg", "est. 1,262 kg" (Uzbek
    /// "taxm. 12,4 kg", "taxm. 1 262 kg").
    /// </summary>
    public static string EstimatedMass(float kilograms, bool uzbek)
    {
        string prefix = uzbek ? "taxm. " : "est. ";
        System.Globalization.NumberFormatInfo format = uzbek ? UzbekNumbers : EnglishNumbers;
        if (kilograms < 1f)
            return prefix + Mathf.Max(1f, Mathf.Round(kilograms * 1000f)).ToString("0", format) + " g";
        if (kilograms < 100f) return prefix + kilograms.ToString("0.0", format) + " kg";
        return prefix + kilograms.ToString("#,0", format) + " kg";
    }

    private static readonly System.Globalization.NumberFormatInfo EnglishNumbers =
        System.Globalization.CultureInfo.InvariantCulture.NumberFormat;
    private static readonly System.Globalization.NumberFormatInfo UzbekNumbers =
        new System.Globalization.NumberFormatInfo { NumberDecimalSeparator = ",", NumberGroupSeparator = " " };

    // The Options page.
    public static readonly HudString LanguageCaption = new HudString("LANGUAGE", "TIL");
    // Each language's name in its own language, the same in both columns.
    public static readonly HudString EnglishName = new HudString("English", "English");
    public static readonly HudString UzbekName = new HudString("O‘zbekcha", "O‘zbekcha");
    public static readonly HudString PanelCaption = new HudString("PANEL", "PANEL");
    public static readonly HudString BringPanel = new HudString("Bring panel to me", "Panelni chaqirish");
    public static readonly HudString FollowMe = new HudString("Follow me", "Men bilan yurish");
    public static readonly HudString HelpLabel = new HudString("Help", "Yordam");
    public static readonly HudString HidePanels = new HudString("Hide panels", "Panellarni yashirish");
    // The dark patterns demo's row on the Options page.
    public static readonly HudString TransparencyCaption = new HudString("TRANSPARENCY", "SHAFFOFLIK");
    public static readonly HudString HonestMode = new HudString("Honest mode", "Halol rejim");
    public static readonly HudString WhatWasUsed = new HudString("What was used", "Nima ishlatildi");
    public static readonly HudString PanelFollowsNote = new HudString(
        "The panel stands beside the car on your side. Move it with the bar under it; it then stays where you put it.",
        "Panel avtomobil yonida, siz turgan tomonda turadi. Uni ostidagi tutqich bilan ko‘chiring; keyin u siz " +
        "qo‘ygan joyda qoladi.");
    public static readonly HudString PanelPinnedNote = new HudString(
        "The panel stays where you put it. Follow me or Bring panel to me puts it back beside the car.",
        "Panel siz qo‘ygan joyda turadi. Men bilan yurish yoki Panelni chaqirish uni avtomobil yoniga qaytaradi.");
    public static readonly HudString DesktopOptionsNote = new HudString(
        "Keys 1 to 4 switch the tabs; H opens the help.",
        "1 dan 4 gacha tugmalar bo‘limlarni almashtiradi; H yordamni ochadi.");
    /// <summary>Options note on the floating desktop panel.</summary>
    public static readonly HudString FloatingOptionsNote = new HudString(
        "The panel stands beside the car. 1 to 4 switch the tabs, C folds the panel, H opens the help; drag the " +
        "white bar under it to move it.",
        "Panel avtomobil yonida turadi. 1 dan 4 gacha tugmalar bo‘limlarni almashtiradi, C panelni yig‘adi, H " +
        "yordamni ochadi; ko‘chirish uchun ostidagi oq tutqichni suring.");

    public static readonly HudString HelpTitle = new HudString("Controls", "Boshqaruv");
    public static readonly HudString HelpDesktop = new HudString("KEYBOARD AND MOUSE", "KLAVIATURA VA SICHQONCHA");
    public static readonly HudString HelpXr = new HudString("XR CONTROLLERS", "XR KONTROLLERLARI");
    public static readonly HudString HelpHands = new HudString("HANDS", "QO‘LLAR");
    public static readonly HudString HelpCloseDesktop = new HudString(
        "H or click outside to close", "Yopish uchun H yoki tashqariga bosing");
    public static readonly HudString HelpCloseXr = new HudString(
        "Press ? again to close", "Yopish uchun ? tugmasini yana bosing");
    public static readonly HudString HelpCloseFloating = new HudString(
        "H or ? again to close", "Yopish uchun H yoki ? tugmasini yana bosing");

    public static readonly HudString CursorLocked = new HudString("free the cursor", "kursorni bo‘shatish");
    public static readonly HudString CursorFree = new HudString("look around", "atrofga qarash");

    /// <summary>Desktop hint near the car. The Tab entry's text follows the cursor state.</summary>
    public static readonly HudKey[] HintNear =
    {
        new HudKey("WASD", "move", "yurish"), new HudKey("Mouse", "Sichqoncha", "look", "qarash"),
        new HudKey("Click", "Bosish", "select", "tanlash"), new HudKey("Drag", "Sudrash", "move a part", "qismni ko‘chirish"),
        new HudKey("T", "X-ray", "rentgen"), new HudKey("O", "explode", "ajratish"), new HudKey("R", "back", "orqaga"),
        new HudKey("Tab", "cursor", "kursor"), new HudKey("I", "hide panels", "panellarni yashirish"),
        new HudKey("H", "help", "yordam")
    };

    /// <summary>Desktop hint near the car while something is selected.</summary>
    public static readonly HudKey[] HintNearSelected =
    {
        new HudKey("WASD", "move", "yurish"), new HudKey("Click", "Bosish", "select", "tanlash"),
        new HudKey("Drag", "Sudrash", "move a part", "qismni ko‘chirish"), new HudKey("F", "inspect", "yaqindan ko‘rish"),
        new HudKey("X", "isolate", "alohida"),
        new HudKey("B", "bring", "keltirish"), new HudKey("R", "back", "orqaga"),
        new HudKey("Tab", "cursor", "kursor"), new HudKey("H", "help", "yordam")
    };

    /// <summary>Desktop hint near the car while the visitor has hidden the panels (I).</summary>
    public static readonly HudKey[] HintHidden =
    {
        new HudKey("WASD", "move", "yurish"), new HudKey("Mouse", "Sichqoncha", "look", "qarash"),
        new HudKey("Click", "Bosish", "select", "tanlash"), new HudKey("Drag", "Sudrash", "move a part", "qismni ko‘chirish"),
        new HudKey("Tab", "cursor", "kursor"), new HudKey("I", "show panels", "panellarni ko‘rsatish"),
        new HudKey("H", "help", "yordam")
    };

    // The same in a small window (CarExplorerHudScaler.Compact): only what the panels do not show already.
    public static readonly HudKey[] HintNearCompact =
    {
        new HudKey("Click", "Bosish", "select", "tanlash"), new HudKey("Drag", "Sudrash", "move a part", "qismni ko‘chirish"),
        new HudKey("Tab", "cursor", "kursor"),
        new HudKey("I", "hide panels", "panellarni yashirish"), new HudKey("H", "help", "yordam")
    };

    public static readonly HudKey[] HintNearSelectedCompact =
    {
        new HudKey("F", "inspect", "yaqindan ko‘rish"), new HudKey("Tab", "cursor", "kursor"),
        new HudKey("I", "hide panels", "panellarni yashirish"), new HudKey("H", "help", "yordam")
    };

    public static readonly HudKey[] HintHiddenCompact =
    {
        new HudKey("Tab", "cursor", "kursor"), new HudKey("I", "show panels", "panellarni ko‘rsatish"),
        new HudKey("H", "help", "yordam")
    };

    public static readonly HudKey[] HintFarCompact =
    {
        new HudKey("WASD", "move", "yurish"), new HudKey("Tab", "cursor", "kursor"), new HudKey("H", "help", "yordam")
    };

    /// <summary>Desktop hint while the inspect camera orbits a node (CarExplorerInspect.Active).</summary>
    public static readonly HudKey[] HintInspect =
    {
        new HudKey("Drag", "Sudrash", "orbit", "aylantirish"), new HudKey("Right-drag", "O‘ng sudrash", "pan", "surish"),
        new HudKey("Wheel", "G‘ildirak", "zoom", "yaqinlashtirish"), new HudKey("F / Esc", "walk", "yurish"),
        new HudKey("H", "help", "yordam")
    };

    /// <summary>Desktop hint away from the car (outside, on the way in). The entrance doors open on approach.</summary>
    public static readonly HudKey[] HintFar =
    {
        new HudKey("WASD", "move", "yurish"), new HudKey("Mouse", "Sichqoncha", "look", "qarash"),
        new HudKey("Tab", "cursor", "kursor"), new HudKey("H", "help", "yordam")
    };

    public static readonly HudKey[] HintXr =
    {
        new HudKey("Trigger", "Tetik", "select", "tanlash"), new HudKey("Grip", "Yon tugma", "grab", "ushlash"),
        new HudKey("A", "next view", "keyingi ko‘rinish"), new HudKey("B", "back", "orqaga"),
        new HudKey("Menu", "Menyu", "reset", "asl holat")
    };

    /// <summary>XR hint line while tracked hands are in use (at most four entries).</summary>
    public static readonly HudKey[] HintXrHands =
    {
        new HudKey("Pinch", "Chimdish", "select", "tanlash"),
        new HudKey("Pinch and pull", "Chimdib tortish", "take a part", "qismni olish"),
        new HudKey("Fingertip", "Barmoq uchi", "press the panel", "panelni bosish"),
        new HudKey("Bar", "Tutqich", "move the panel", "panelni ko‘chirish")
    };

    public static readonly HudKey[] HelpDesktopKeys =
    {
        new HudKey("WASD", "Walk (arrow keys too)", "Yurish (strelkalar ham)"),
        new HudKey("Mouse", "Sichqoncha", "Look around while the cursor is locked",
            "Kursor qulflanganda atrofga qarash"),
        new HudKey("Click", "Bosish",
            "Select a part: screen centre, or the pointer when the cursor is free; click again for the part inside it",
            "Qismni tanlash: ekran markazi yoki erkin kursor; yana bossangiz, uning ichidagi qism tanlanadi"),
        new HudKey("Drag", "Sudrash",
            "Hold a part and move the mouse: it moves with the pointer (the crosshair while you look around); the " +
            "wheel takes it further or nearer; let go and it stays there, at its blue outline it goes back",
            "Qismni bosib turib sichqonchani suring: u kursor bilan birga yuradi (atrofga qaraganingizda nishon " +
            "bilan); g‘ildirak uni uzoqlashtiradi yoki yaqinlashtiradi; qo‘yib yuborsangiz, o‘sha joyda qoladi, " +
            "ko‘k izida qo‘yib yuborsangiz, joyiga qaytadi"),
        new HudKey("Row", "Qator", "Structure: click a row to select it, again for its card; its icon takes it apart",
            "Tuzilma: qatorni bosing, u tanlanadi; yana bossangiz, tavsifi ochiladi; belgisi uni ajratadi"),
        new HudKey("F", "Inspect the selection: drag to orbit, right-drag to pan, wheel to zoom; F or Esc walks on",
            "Tanlanganni yaqindan ko‘rish: sudrab aylantiring, o‘ng tugma bilan suring, g‘ildirak bilan " +
            "yaqinlashtiring; F yoki Esc — yurishga qaytish"),
        new HudKey("T", "X-ray on / off", "Rentgenni yoqish / o‘chirish"),
        new HudKey("O", "Explode the whole car", "Butun avtomobilni ajratish"),
        new HudKey("R", "One step back (moved parts go back first)",
            "Bir qadam orqaga (ko‘chirilgan qismlar avval joyiga qaytadi)"),
        new HudKey("X", "Isolate the selection / show the whole car",
            "Tanlanganni alohida ko‘rsatish / butun avtomobil"),
        new HudKey("B", "Place the selection in front of me", "Tanlanganni oldimga keltirish"),
        new HudKey("- / =", "Expand the exploded car less / more", "Ajratilgan avtomobilni kamroq / ko‘proq yoyish"),
        new HudKey(", / .", "Rotate the unit that is out", "Chiqarilgan bo‘lakni burish"),
        new HudKey("Home", "Complete car (reset all)", "To‘liq avtomobil (asl holat)"),
        new HudKey("1 2 3 4", "Tabs: Adjust, Explore, Engineer, Options",
            "Bo‘limlar: Amallar, O‘rganish, Muhandis, Sozlamalar"),
        new HudKey("Esc", "Clear the selection, free the cursor; while dragging, put the part back",
            "Tanlovni bekor qilish, kursorni bo‘shatish; sudrayotganda qismni joyiga qaytarish"),
        new HudKey("Tab", "Free / lock the cursor to use the panels",
            "Panellar uchun kursorni bo‘shatish / qulflash"),
        new HudKey("E", "Entrance doors: they open as you approach; E opens or closes them by hand",
            "Kirish eshiklari yaqinlashganda o‘zi ochiladi; E — qo‘lda ochish / yopish"),
        new HudKey("P", "Explore: Structure list on / off", "O‘rganish: Tuzilma ro‘yxatini ochish / yopish"),
        new HudKey("I", "Hide / show all panels", "Barcha panellarni yashirish / ko‘rsatish"),
        new HudKey("Q / U", "English / Uzbek", "Inglizcha / O‘zbekcha"),
        new HudKey("H", "This help", "Ushbu yordam")
    };

    /// <summary>XR help with controllers.</summary>
    public static readonly HudKey[] HelpXrKeys =
    {
        new HudKey("Trigger", "Tetik",
            "Select a part along the ray; again for the part inside it; press panel buttons",
            "Nur bo‘ylab qismni tanlash; yana bossangiz, uning ichidagi qism tanlanadi; panel tugmalarini bosish"),
        new HudKey("Grip", "Yon tugma",
            "Grab a part up close or along the ray: it moves and turns with your hand; let go and it stays there, " +
            "let go at its blue outline and it goes back",
            "Qismni yaqindan yoki nur bilan ushlang: u qo‘lingiz bilan birga yuradi va buriladi; qo‘yib yuborsangiz, " +
            "o‘sha joyda qoladi, ko‘k izida qo‘yib yuborsangiz, joyiga qaytadi"),
        new HudKey("A", "Next view: normal, X-ray, exploded", "Keyingi ko‘rinish: oddiy, rentgen, ajratilgan"),
        new HudKey("B", "One step back", "Bir qadam orqaga"),
        new HudKey("Menu", "Menyu", "Complete car (left controller)", "To‘liq avtomobil (chap kontroller)"),
        new HudKey("Stick", "Joystik", "Scroll a list on the panel", "Paneldagi ro‘yxatni aylantirish"),
        new HudKey("Bar", "Tutqich",
            "Point at the white bar under the panel and hold the trigger, or grip it up close, to move the panel",
            "Panelni ko‘chirish uchun uning ostidagi oq tutqichga qaratib tetikni bosib turing yoki yaqindan yon " +
            "tugma bilan ushlang"),
        new HudKey("Sticks", "Joystiklar", "Move and turn", "Yurish va burilish")
    };

    /// <summary>XR help while tracked hands are in use.</summary>
    public static readonly HudKey[] HelpHandsKeys =
    {
        new HudKey("Pinch", "Chimdish",
            "Point at a part and pinch briefly: it is selected; again for the part inside it",
            "Qismga qaratib qisqa chimdang: u tanlanadi; yana chimdasangiz, uning ichidagi qism tanlanadi"),
        new HudKey("Pinch and pull", "Chimdib tortish",
            "Hold the pinch and move the hand: the part comes with it; let go and it stays there",
            "Chimdib turib qo‘lni siljiting: qism u bilan birga keladi; qo‘yib yuborsangiz, o‘sha joyda qoladi"),
        new HudKey("Blue outline", "Ko‘k iz",
            "Let go of a part at its blue outline to put it back; Return parts on Adjust brings them all back",
            "Qismni joyiga qaytarish uchun uni ko‘k izida qo‘yib yuboring; Amallar bo‘limidagi Qismlarni qaytarish " +
            "hammasini qaytaradi"),
        new HudKey("Fingertip", "Barmoq uchi",
            "Close up, touch the panel: tabs, tiles and buttons; slide a slider along its track",
            "Yaqindan panelga teging: bo‘limlar, plitkalar va tugmalar; slayderni yo‘lagi bo‘ylab suring"),
        new HudKey("Point and pinch", "Qaratib chimdish",
            "Use the panel from further away with the hand's ray",
            "Panelni uzoqroqdan qo‘l nuri bilan boshqaring"),
        new HudKey("Bar", "Tutqich",
            "Pinch the white bar under the panel to move it; it then stays where you put it",
            "Panelni ko‘chirish uchun uning ostidagi oq tutqichni chimdang; keyin u siz qo‘ygan joyda qoladi"),
        new HudKey("Back", "Orqaga",
            "One step back: the arrow at the top left of the panel",
            "Bir qadam orqaga: panelning yuqori chap burchagidagi strelka")
    };

    /// <summary>
    /// The floating desktop panel's help, in its page area: the keyboard and mouse in short rows, two columns of ten
    /// (moving and selecting, then the car and the panel; I hides the panel, C folds it to its strip and opens it).
    /// </summary>
    public static readonly HudKey[] HelpFloatingKeys =
    {
        new HudKey("WASD", "Walk (arrow keys too)", "Yurish (strelkalar ham)"),
        new HudKey("Mouse", "Sichqoncha", "Look around", "Atrofga qarash"),
        new HudKey("Tab", "Free / lock the cursor", "Kursorni bo‘shatish / qulflash"),
        new HudKey("Click", "Bosish", "Select; hold and drag to move", "Tanlash; bosib sursangiz, ko‘chadi"),
        new HudKey("F", "Inspect the selection", "Yaqindan ko‘rish"),
        new HudKey("Esc", "Clear the selection", "Tanlovni bekor qilish"),
        new HudKey("R", "One step back", "Bir qadam orqaga"),
        new HudKey("Home", "Complete car (reset all)", "To‘liq avtomobil (asl holat)"),
        new HudKey("E", "Entrance doors", "Kirish eshiklari"),
        new HudKey("Q / U", "English / Uzbek", "Inglizcha / O‘zbekcha"),
        new HudKey("T", "X-ray on / off", "Rentgenni yoqish / o‘chirish"),
        new HudKey("O", "Explode the whole car", "Butun avtomobilni ajratish"),
        new HudKey("- / =", "Expand less / more", "Kamroq / ko‘proq yoyish"),
        new HudKey("X", "Isolate the selection", "Alohida ko‘rsatish"),
        new HudKey("B", "Place it in front of me", "Oldimga keltirish"),
        new HudKey(", / .", "Rotate the unit that is out", "Chiqarilgan bo‘lakni burish"),
        new HudKey("1 2 3 4", "Panel tabs", "Panel bo‘limlari"),
        new HudKey("P", "Structure list on / off", "Tuzilma ro‘yxatini ochish / yopish"),
        new HudKey("I / C", "Hide / fold the panel", "Panelni yashirish / yig‘ish"),
        new HudKey("H", "This help", "Ushbu yordam")
    };

    // ------------------------------------------------------------------ materials

    private static Dictionary<string, string> materialTerms;
    private static readonly Dictionary<string, string> materialCache = new Dictionary<string, string>();

    /// <summary>
    /// The Uzbek (Latin) name of a material the model gives in English (CarStructureNode.Material), for the card.
    /// The car's materials are in a phrase table, so they read naturally; a material added later is translated term
    /// by term: list items (", "), "and", "or", "in", "over" and "with" become Uzbek phrases, grades and codes
    /// (6082-T6, 10.9, 100Cr6, EN-GJS-500, EPDM) stay as they are, and a word the table does not know stays in
    /// English. Each string is translated once and cached.
    /// </summary>
    public static string MaterialUzbek(string english)
    {
        if (string.IsNullOrEmpty(english)) return english ?? string.Empty;
        if (materialCache.TryGetValue(english, out string cached)) return cached;
        string trimmed = english.Trim();
        string uzbek = Capitalise(Terms.TryGetValue(trimmed.ToLowerInvariant(), out string whole)
            ? whole
            : TranslateList(trimmed));
        materialCache[english] = uzbek;
        return uzbek;
    }

    /// <summary>The material in the card's language.</summary>
    public static string MaterialName(string english, bool uzbek) => uzbek ? MaterialUzbek(english) : english;

    /// <summary>
    /// True when the material table knows the English term (a word or a phrase, any case). For tests: a word of a
    /// material that is neither known nor a grade stays in English on the Uzbek card.
    /// </summary>
    public static bool IsKnownMaterialTerm(string english) =>
        !string.IsNullOrEmpty(english) && Terms.ContainsKey(english.ToLowerInvariant());

    /// <summary>True for a grade, code or acronym that stays as it is (6082-T6, 10.9, 100Cr6, EN-GJS-500, EPDM).</summary>
    public static bool IsMaterialCode(string word)
    {
        if (string.IsNullOrEmpty(word)) return false;
        bool letters = false, lower = false;
        foreach (char ch in word)
        {
            if (char.IsDigit(ch)) return true;
            if (char.IsLetter(ch))
            {
                letters = true;
                if (char.IsLower(ch)) lower = true;
            }
        }
        return letters && !lower && word.Length >= 2;
    }

    // "A, B; C": each item on its own (commas inside brackets stay with their item).
    private static string TranslateList(string text)
    {
        StringBuilder joined = null;
        int depth = 0, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '(') depth++;
            else if (ch == ')') depth = depth > 0 ? depth - 1 : 0;
            else if ((ch == ',' || ch == ';') && depth == 0)
            {
                if (joined == null) joined = new StringBuilder();
                joined.Append(TranslateItem(text.Substring(start, i - start).Trim())).Append(ch).Append(' ');
                start = i + 1;
            }
        }
        string last = TranslateItem(text.Substring(start).Trim());
        return joined == null ? last : joined.Append(last).ToString();
    }

    private static readonly string[] JoinsEnglish = { " and ", " & ", " or ", " / ", " + " };
    private static readonly string[] JoinsUzbek = { " va ", " va ", " yoki ", " / ", " + " };

    private static string TranslateItem(string item)
    {
        if (item.Length == 0) return item;
        if (Terms.TryGetValue(item.ToLowerInvariant(), out string whole)) return whole;

        // "A (B)": the note in brackets on its own.
        int open = item.IndexOf('(');
        int close = item.LastIndexOf(')');
        if (open >= 0 && close > open)
        {
            string before = item.Substring(0, open).Trim();
            string inside = item.Substring(open + 1, close - open - 1).Trim();
            string after = item.Substring(close + 1).Trim();
            string result = (before.Length > 0 ? TranslateItem(before) + " " : string.Empty) + "(" +
                            TranslateList(inside) + ")";
            return after.Length > 0 ? result + " " + TranslateItem(after) : result;
        }

        // Two materials: "A and B", "A or B", "A / B".
        for (int i = 0; i < JoinsEnglish.Length; i++)
        {
            int at = item.IndexOf(JoinsEnglish[i], System.StringComparison.OrdinalIgnoreCase);
            if (at <= 0) continue;
            return TranslateItem(item.Substring(0, at).Trim()) + JoinsUzbek[i] +
                   TranslateItem(item.Substring(at + JoinsEnglish[i].Length).Trim());
        }

        // One material in, over or with another: Uzbek names the place first.
        int inAt = item.IndexOf(" in ", System.StringComparison.OrdinalIgnoreCase);
        if (inAt > 0)
        {
            string place = TranslateItem(item.Substring(inAt + 4).Trim());
            string what = TranslateItem(item.Substring(0, inAt).Trim());
            bool word = place.Length > 0 && char.IsLetter(place[place.Length - 1]) &&
                        char.IsLower(place[place.Length - 1]);
            return place + (word ? "dagi " : "-dagi ") + what;
        }
        foreach (string over in new[] { " over ", " on " })
        {
            int at = item.IndexOf(over, System.StringComparison.OrdinalIgnoreCase);
            if (at <= 0) continue;
            return TranslateItem(item.Substring(at + over.Length).Trim()) + " ustida " +
                   TranslateItem(item.Substring(0, at).Trim());
        }
        int withAt = item.IndexOf(" with ", System.StringComparison.OrdinalIgnoreCase);
        if (withAt > 0)
            return TranslateItem(item.Substring(0, withAt).Trim()) + ", " +
                   TranslateItem(item.Substring(withAt + 6).Trim()) + " bilan";

        return TranslateWords(item);
    }

    // Word by word, taking the longest known term first ("chilled cast iron" before "cast iron" before "iron").
    private static string TranslateWords(string text)
    {
        string[] words = text.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
        var result = new StringBuilder();
        int i = 0;
        while (i < words.Length)
        {
            // English articles have no Uzbek word ("in a glass-fibre sleeve").
            string article = words[i].ToLowerInvariant();
            if (article == "a" || article == "an" || article == "the")
            {
                i++;
                continue;
            }
            string term = null;
            int taken = 1;
            for (int n = System.Math.Min(4, words.Length - i); n >= 2 && term == null; n--)
            {
                if (Terms.TryGetValue(string.Join(" ", words, i, n).ToLowerInvariant(), out string found))
                {
                    term = found;
                    taken = n;
                }
            }
            if (term == null) term = TranslateWord(words[i]);
            if (result.Length > 0) result.Append(' ');
            result.Append(term);
            i += taken;
        }
        return result.ToString();
    }

    private static string TranslateWord(string word)
    {
        string lower = word.ToLowerInvariant();
        if (Terms.TryGetValue(lower, out string known)) return known;
        if (IsMaterialCode(word)) return word;
        // A plural the table knows in the singular: "inserts" -> "qo‘ymalar".
        if (lower.Length > 3 && lower[lower.Length - 1] == 's' &&
            Terms.TryGetValue(lower.Substring(0, lower.Length - 1), out string single) && single.IndexOf(' ') < 0)
            return single + "lar";
        // Hyphenated: each part on its own ("zinc-nickel" -> "rux-nikel", "laser-welded" -> "lazer payvandlangan").
        int dash = lower.IndexOf('-');
        if (dash > 0 && dash < lower.Length - 1)
        {
            string[] parts = word.Split('-');
            bool participle = parts[parts.Length - 1].EndsWith("ed", System.StringComparison.OrdinalIgnoreCase);
            var joined = new StringBuilder();
            bool any = false;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                string translated = part;
                if (Terms.TryGetValue(part.ToLowerInvariant(), out string found))
                {
                    translated = found;
                    any = true;
                }
                if (i > 0) joined.Append(participle ? ' ' : '-');
                joined.Append(translated);
            }
            if (any) return joined.ToString();
        }
        // Unknown: stays in English.
        return word;
    }

    private static string Capitalise(string text)
    {
        if (string.IsNullOrEmpty(text) || !char.IsLower(text[0])) return text;
        return char.ToUpperInvariant(text[0]) + text.Substring(1);
    }

    private static Dictionary<string, string> Terms
    {
        get
        {
            if (materialTerms != null) return materialTerms;
            var t = new Dictionary<string, string>(400);
            void Add(string uzbek, params string[] english)
            {
                foreach (string key in english) t[key] = uzbek;
            }

            // Steels.
            Add("po‘lat", "steel");
            Add("po‘latlar", "steels");
            Add("quyma po‘lat", "cast steel");
            Add("bolg‘alangan po‘lat", "forged steel", "drop-forged steel");
            Add("prujina po‘lati", "spring steel");
            Add("klapan po‘lati", "valve steel");
            Add("podshipnik po‘lati", "bearing steel");
            Add("asbob po‘lati", "tool steel");
            Add("zanglamaydigan po‘lat", "stainless steel", "stainless");
            Add("uglerodli po‘lat", "carbon steel");
            Add("kam uglerodli po‘lat", "low-carbon steel", "mild steel");
            Add("yuqori uglerodli po‘lat", "high-carbon steel");
            Add("legirlangan po‘lat", "alloy steel");
            Add("borli po‘lat", "boron steel");
            Add("xromli po‘lat", "chrome steel");
            Add("konstruksion po‘lat", "structural steel");
            Add("elektrotexnik po‘lat", "electrical steel", "silicon steel");
            Add("list po‘lat", "sheet steel");
            Add("yuqori mustahkam po‘lat", "high-strength steel");
            Add("xrom-kremniyli prujina po‘lati", "chrome-silicon spring steel");
            Add("xrom-kremniyli", "chrome-silicon");
            Add("xrom-vanadiyli", "chrome-vanadium", "chrome vanadium");
            Add("xrom-molibdenli", "chrome-molybdenum", "chrome-moly", "chromoly");
            Add("po‘lat quvur", "steel tube", "steel tubing", "steel pipe");

            // Cast irons.
            Add("temir", "iron");
            Add("cho‘yan", "cast iron", "cast-iron");
            Add("kulrang cho‘yan", "grey iron", "gray iron", "grey cast iron", "gray cast iron");
            Add("oqartirilgan cho‘yan", "chilled cast iron", "chilled iron");
            Add("yuqori mustahkam cho‘yan", "ductile iron", "ductile cast iron");
            Add("sharsimon grafitli cho‘yan", "nodular iron", "nodular cast iron", "spheroidal graphite iron",
                "sg iron");
            Add("bolg‘alanuvchan cho‘yan", "malleable iron");
            Add("vermikulyar grafitli cho‘yan", "compacted graphite iron");

            // Light and other metals.
            Add("alyuminiy", "aluminium", "aluminum");
            Add("quyma alyuminiy", "cast aluminium", "cast aluminum", "cast-aluminium", "cast-aluminum");
            Add("alyuminiy qotishmasi", "aluminium alloy", "aluminum alloy");
            Add("magniy", "magnesium");
            Add("magniy qotishmasi", "magnesium alloy");
            Add("titan", "titanium");
            Add("titan qotishmasi", "titanium alloy");
            Add("yengil qotishma", "light alloy", "light-alloy");
            Add("qotishma", "alloy");
            Add("mis", "copper");
            Add("mis qotishmasi", "copper alloy");
            Add("jez", "brass");
            Add("bronza", "bronze");
            Add("xrom", "chrome", "chromium");
            Add("rux", "zinc");
            Add("nikel", "nickel");
            Add("qalay", "tin");
            Add("qo‘rg‘oshin", "lead");
            Add("volfram", "tungsten");
            Add("molibden", "molybdenum");
            Add("vanadiy", "vanadium");
            Add("marganes", "manganese");
            Add("kremniy", "silicon");
            Add("uglerod", "carbon");
            Add("grafit", "graphite");
            Add("litiy", "lithium");
            Add("neodim", "neodymium");
            Add("oltin", "gold");
            Add("kumush", "silver");
            Add("platina", "platinum");
            Add("palladiy", "palladium");
            Add("rodiy", "rhodium");
            Add("kobalt", "cobalt");
            Add("ferrit", "ferrite");
            Add("metall", "metal");
            Add("sinterlangan metall", "sintered metal", "powder metal");

            // Coatings and finishes.
            Add("rux lamelli qoplama", "zinc flake", "zinc-flake", "zinc flake coating");
            Add("ruxlangan", "zinc-plated", "zinc plated", "galvanised", "galvanized");
            Add("issiq usulda ruxlangan", "hot-dip galvanised", "hot-dip galvanized");
            Add("nikellangan", "nickel-plated");
            Add("xromlangan", "chrome-plated", "chromed", "chromium-plated");
            Add("qattiq xromlangan", "hard-chromed", "hard-chrome-plated", "hard chromed");
            Add("anodlangan", "anodised", "anodized");
            Add("bo‘yalgan", "painted");
            Add("qora bo‘yalgan", "black-painted");
            Add("bo‘yoq", "paint");
            Add("kukun bo‘yoqli", "powder-coated", "powder coated");
            Add("kukun bo‘yoq", "powder coat", "powder coating");
            Add("kataforez qoplamali", "e-coated", "electrocoated", "cataphoretic");
            Add("kataforez qoplama", "e-coat", "electrocoat");
            Add("qoplamali", "coated");
            Add("qoplama", "coating", "lining", "linings");
            Add("qoplangan", "plated");
            Add("laklangan", "lacquered", "varnished");
            Add("lak", "lacquer", "varnish");
            Add("emallangan", "enamelled", "enameled");
            Add("emal", "enamel");
            Add("fosfatlangan", "phosphated");
            Add("moylangan", "oiled", "greased");
            Add("grunt", "primer");
            Add("gruntlangan", "primed");
            Add("jilolangan", "polished");
            Add("cho‘tkalangan", "brushed");
            Add("yarim mat", "satin");
            Add("mat", "matte", "matt");
            Add("yaltiroq", "gloss", "glossy");

            // Colours.
            Add("qora", "black");
            Add("oq", "white");
            Add("kulrang", "grey", "gray");
            Add("qizil", "red");
            Add("ko‘k", "blue");
            Add("yashil", "green");
            Add("sariq", "yellow");
            Add("to‘q sariq", "orange");
            Add("jigarrang", "brown");
            Add("to‘q", "dark");
            Add("yorqin", "bright");

            // How it is made.
            Add("quyma", "cast", "moulded", "molded");
            Add("bosim ostida quyilgan", "die-cast", "die cast", "pressure die-cast", "injection-moulded",
                "injection-molded", "injection moulded", "injection molded");
            Add("qolipga quyilgan", "sand-cast", "sand cast");
            Add("aniq quyma", "investment-cast", "investment cast");
            Add("puflab shakllangan", "blow-moulded", "blow-molded");
            Add("bolg‘alangan", "forged", "drop-forged");
            Add("shtamplangan", "pressed", "stamped");
            Add("mexanik ishlangan", "machined");
            Add("prokatlangan", "rolled");
            Add("sovuq prokatlangan", "cold-rolled");
            Add("issiq prokatlangan", "hot-rolled");
            Add("ekstruziyalangan", "extruded");
            Add("cho‘zilgan", "drawn");
            Add("sovuq cho‘zilgan", "cold-drawn");
            Add("payvandlangan", "welded");
            Add("kavsharlangan", "brazed", "soldered");
            Add("toblangan", "hardened", "tempered", "quenched", "toughened");
            Add("sementlangan", "case-hardened", "carburised", "carburized");
            Add("induksion toblangan", "induction-hardened");
            Add("to‘liq toblangan", "through-hardened");
            Add("termik ishlangan", "heat-treated");
            Add("yumshatilgan", "annealed");
            Add("azotlangan", "nitrided");
            Add("drobli ishlangan", "shot-peened");
            Add("sinterlangan", "sintered");
            Add("o‘rilgan", "braided");
            Add("to‘qilgan", "woven", "knitted");
            Add("tikilgan", "stitched");
            Add("armirlangan", "reinforced");
            Add("shisha tolali", "glass-filled", "glass-fibre", "glass-fiber", "glass fibre-reinforced",
                "glass-fibre-reinforced", "glass-fiber-reinforced");
            Add("shisha tola bilan armirlangan", "glass-reinforced");
            Add("tola bilan armirlangan", "fibre-reinforced", "fiber-reinforced");
            Add("to‘ldirilgan", "filled");
            Add("ko‘p qatlamli", "laminated");
            Add("tonirovkalangan", "tinted");
            Add("izolyatsiyalangan", "insulated");
            Add("yopishtirilgan", "bonded");
            Add("vulkanlangan", "vulcanised", "vulcanized");
            Add("teshikli", "perforated");
            Add("gofrirlangan", "corrugated");
            Add("ko‘pirtirilgan", "expanded");
            Add("quvursimon", "tubular");
            Add("ichi bo‘sh", "hollow");
            Add("yaxlit", "solid");
            Add("egiluvchan", "flexible");
            Add("qattiq", "rigid", "hard");
            Add("yumshoq", "soft");
            Add("yuqori mustahkam", "high-strength");
            Add("kam uglerodli", "low-carbon");
            Add("yuqori uglerodli", "high-carbon");
            Add("yengil", "light", "lightweight");
            Add("og‘ir", "heavy");
            Add("issiqbardosh", "heat-resistant");
            Add("yuqori haroratga chidamli", "high-temperature");
            Add("olovbardosh", "fire-resistant", "flame-retardant");
            Add("yarim shaffof", "translucent");
            Add("shaffof", "transparent", "clear");
            Add("tabiiy", "natural");
            Add("sintetik", "synthetic");
            Add("organik", "organic");
            Add("yarim metall", "semi-metallic");
            Add("kam metalli", "low-metallic");
            Add("yuqori kuchlanishli", "high-voltage", "high voltage");
            Add("qo‘rg‘oshin-kislotali", "lead-acid");
            Add("litiy-ionli", "lithium-ion", "li-ion");
            Add("asbestsiz", "asbestos-free");
            Add("lazer", "laser");

            // Rubbers and plastics.
            Add("rezina", "rubber");
            Add("tabiiy kauchuk", "natural rubber");
            Add("sintetik kauchuk", "synthetic rubber");
            Add("xloropren kauchuk", "chloroprene rubber");
            Add("xloropren", "chloroprene");
            Add("neopren", "neoprene");
            Add("nitril kauchuk", "nitrile rubber");
            Add("nitril", "nitrile");
            Add("silikon rezina", "silicone rubber");
            Add("silikon", "silicone");
            Add("ftorelastomer", "fluoroelastomer");
            Add("EPDM", "epdm");
            Add("NBR", "nbr");
            Add("FKM", "fkm");
            Add("elastomer", "elastomer");
            Add("termoplastik elastomer", "thermoplastic elastomer");
            Add("termoplastik", "thermoplastic");
            Add("termoreaktiv plastmassa", "thermoset");
            Add("plastmassa", "plastic");
            Add("plastmassalar", "plastics");
            Add("polimer", "polymer");
            Add("poliamid", "polyamide");
            Add("neylon", "nylon");
            Add("shisha tolali neylon", "glass-filled nylon");
            Add("shisha tolali poliamid", "glass-filled polyamide");
            Add("polipropilen", "polypropylene");
            Add("polietilen", "polyethylene");
            Add("polikarbonat", "polycarbonate");
            Add("poliuretan", "polyurethane");
            Add("poliefir", "polyester");
            Add("polistirol", "polystyrene");
            Add("poliatsetal", "polyoxymethylene", "acetal");
            Add("akril", "acrylic");
            Add("PVX", "pvc");
            Add("ABS", "abs");
            Add("PTFE", "ptfe");
            Add("epoksid", "epoxy");
            Add("smola", "resin");
            Add("kompozit", "composite");
            Add("tola", "fibre", "fiber");
            Add("uglerod tolasi", "carbon fibre", "carbon fiber");
            Add("uglerod tolali", "carbon-fibre", "carbon-fiber");
            Add("shisha tola", "glass fibre", "glass fiber");
            Add("uglerod tolali kompozit", "carbon fibre composite", "carbon fiber composite",
                "carbon-fibre composite", "carbon-fiber composite");
            Add("uglerod tola bilan armirlangan polimer", "carbon fibre reinforced polymer",
                "carbon-fibre reinforced polymer", "carbon fiber reinforced polymer",
                "carbon-fiber reinforced polymer", "cfrp");
            Add("shisha tola bilan armirlangan polimer", "glass fibre reinforced polymer",
                "glass-fibre reinforced polymer", "glass fiber reinforced polymer", "gfrp");
            Add("aramid", "aramid");
            Add("kevlar", "kevlar");

            // Glass, ceramics, trim.
            Add("shisha", "glass");
            Add("xavfsiz shisha", "safety glass");
            Add("toblangan shisha", "tempered glass", "toughened glass");
            Add("ko‘p qatlamli shisha", "laminated glass");
            Add("keramika", "ceramic", "ceramics");
            Add("uglerod-keramika", "carbon-ceramic");
            Add("charm", "leather");
            Add("sintetik charm", "synthetic leather", "faux leather", "artificial leather");
            Add("mato", "fabric", "cloth");
            Add("tekstil", "textile");
            Add("alkantara", "alcantara");
            Add("zamsh", "suede");
            Add("paxta", "cotton");
            Add("jun", "wool");
            Add("vinil", "vinyl");
            Add("gilam", "carpet");
            Add("ko‘pik", "foam");
            Add("poliuretan ko‘pik", "polyurethane foam");
            Add("kigiz", "felt");
            Add("po‘kak", "cork");
            Add("yog‘och", "wood");
            Add("qog‘oz", "paper");
            Add("karton", "cardboard");

            // Forms and other terms.
            Add("filtr materiali", "filter media", "filter medium");
            Add("filtr qog‘ozi", "filter paper");
            Add("filtr", "filter");
            Add("material", "media", "material");
            Add("friksion material", "friction material");
            Add("friksion", "friction");
            Add("aralashma", "compound");
            Add("quvur", "tube", "tubing", "pipe");
            Add("shlang", "hose");
            Add("o‘rilgan shlang", "braided hose");
            Add("sim", "wire");
            Add("kabel", "cable");
            Add("list", "sheet");
            Add("plastina", "plate");
            Add("sterjen", "bar", "rod");
            Add("to‘r", "mesh");
            Add("korpus", "housing", "case");
            Add("qobiq", "jacket", "sheath");
            Add("izolyatsiya", "insulation");
            Add("o‘zak", "core");
            Add("o‘ram", "winding");
            Add("qo‘yma", "insert");
            Add("vtulka", "bushing", "bush");
            Add("zichlagich", "seal");
            Add("qistirma", "gasket");
            Add("ekran", "shield");
            Add("issiqlik ekrani", "heat shield");
            Add("magnit", "magnet");
            Add("elektrolit", "electrolyte");
            Add("kislota", "acid");
            Add("suyuqlik", "fluid");
            Add("moy", "oil");
            Add("surkov moyi", "grease");
            Add("gel", "gel");
            Add("asalari uyasimon", "honeycomb");
            Add("element", "element");
            Add("klemma", "terminal");
            Add("akkumulyator", "battery");

            // More terms for systems still to come (brakes, electrics, cooling, trim): new internals translate too.
            Add("fenol", "phenolic");
            Add("fenol smolasi", "phenolic resin");
            Add("slyuda", "mica");
            Add("missiz", "copper-free");
            Add("qo‘rg‘oshinsiz", "lead-free");
            Add("qalaylangan", "tin-plated", "tinned");
            Add("kumushlangan", "silver-plated");
            Add("oltin qoplangan", "gold-plated");
            Add("qoplamali", "lined");
            Add("tsellyuloza", "cellulose");
            Add("burmali", "pleated");
            Add("faollashtirilgan ko‘mir", "activated carbon", "activated charcoal");
            Add("shpon", "veneer");
            Add("yog‘och shpon", "wood veneer");
            Add("yong‘oq", "walnut");
            Add("mikrotola", "microfibre", "microfiber");
            Add("linza", "lens");
            Add("reflektor", "reflector");
            Add("plastina", "lamination", "lamina");
            Add("plastinalar", "laminations");
            Add("sulfat", "sulphuric", "sulfuric");
            Add("sulfat kislota", "sulphuric acid", "sulfuric acid");
            Add("sovutish suyuqligi", "coolant");
            Add("antifriz", "antifreeze");
            Add("glikol", "glycol");
            Add("tormoz suyuqligi", "brake fluid");
            Add("motor moyi", "engine oil");
            Add("shovqin yutuvchi", "sound-deadening", "sound-absorbing", "acoustic");
            Add("izolyatsion", "insulating");
            Add("issiqlik izolyatsion", "heat-insulating", "thermal");
            Add("dempfer", "damping");
            Add("bitum", "bitumen");
            Add("mastika", "mastic");
            Add("germetik", "sealant");
            Add("yelim", "adhesive", "glue");
            Add("ruxlangan", "galvannealed");
            Add("mis-nikel", "copper-nickel");
            Add("nikel-metallgidrid", "nickel-metal hydride", "nimh");
            Add("ko‘mir", "charcoal");
            Add("teri", "hide");
            Add("kord", "cord");
            Add("po‘lat kord", "steel cord");
            Add("to‘qima", "weave");
            Add("dekorativ", "decorative");
            Add("yuqori zichlikdagi", "high-density");
            Add("past zichlikdagi", "low-density");
            Add("issiqqa chidamli", "heat-resistant");
            Add("zanglashga chidamli", "corrosion-resistant");
            Add("o‘tkazuvchan", "conductive");
            Add("tormoz", "brake");
            Add("ishqalanish qoplamasi", "friction lining", "brake lining");
            Add("disk", "disc", "disk");
            Add("kolodka", "pad");
            Add("kolodkalar", "pads");
            Add("qoplam", "skin");
            Add("bo‘yoq qatlami", "paint layer");
            Add("element", "cell");
            Add("elementlar", "cells");
            Add("to‘shama", "mat");
            Add("to‘shamalar", "mats");
            Add("tormoz kolodkasi", "brake pad");
            Add("tormoz kolodkalari", "brake pads");
            Add("tormoz diski", "brake disc", "brake disk", "brake rotor");
            Add("va", "and");
            Add("yoki", "or");
            Add("bilan", "with");

            // Terms of the generated internals' materials (brakes, drivetrain, fuel, cooling, electrical, structure).
            Add("elektronika", "electronics");
            Add("issiqlik tarqatgich", "heat sink");
            Add("qopqoq", "cover");
            Add("quritgich", "desiccant");
            Add("himoya quvuri", "conduit");
            Add("lenta", "tape");
            Add("ikki fazali", "dual-phase");
            Add("issiq shakllangan", "hot-formed");
            Add("aniq shtamplangan", "fine-blanked");
            Add("choksiz", "seamless");
            Add("o‘zgaruvchan qalinlikda prokatlangan", "tailor rolled", "tailor-rolled");
            Add("koekstruziya", "coextrusion");
            Add("xomut", "clamp");
            Add("yo‘l", "track");
            Add("g‘ilof", "boot", "sleeve");
            Add("uch", "end");
            Add("ushlagich", "retainer");
            Add("g‘altak", "coil");
            Add("kollektor", "header");
            Add("to‘qima qobiq", "braid");
            Add("korpus", "body");
            Add("stakan", "can");
            Add("dasta", "grip");
            Add("tayoqcha", "stalk");
            Add("qulf", "buckle");
            Add("astar", "liner");
            Add("rezba", "thread");
            Add("kontakt", "contact");
            // Units and codes written the same way in Uzbek.
            Add("mm", "mm");
            Add("mm²", "mm²");
            Add("MPa", "mpa");
            Add("NdFeB", "ndfeb");
            Add("x", "x");

            // The car's materials as a whole, where a phrase reads better than its words.
            Add("alyuminiy korpusdagi po‘lat", "steel in aluminium housing", "steel in aluminum housing");
            Add("po‘lat ustida plastmassa", "plastic over steel");
            Add("alyuminiy korpus, mis o‘ramlar", "aluminium housing, copper windings");

            materialTerms = t;
            return t;
        }
    }
}
