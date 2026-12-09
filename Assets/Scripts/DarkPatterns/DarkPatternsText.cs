/// <summary>The dark patterns demo's texts in English and Uzbek (Latin script, U+2018 for the apostrophe).</summary>
public static class DarkPatternsText
{
    // The test drive stand and its configurator.
    public static readonly HudString Eyebrow = new HudString("TEST DRIVE", "TEST-DRAYV");
    public static readonly HudString ConfigureEyebrow = new HudString("TEST DRIVE  ·  CONFIGURE YOURS", "TEST-DRAYV  ·  O‘ZINGIZGA MOSLANG");
    public static readonly HudString Power = new HudString("Power", "Quvvat");
    public static readonly HudString Sprint = new HudString("0–100 km/h", "0–100 km/soat");
    public static readonly HudString TopSpeed = new HudString("Top speed", "Maks. tezlik");
    public static readonly HudString Start = new HudString("Start test drive", "Test-drayvni boshlash");
    public static readonly HudString Hint = new HudString("Tap or point at a button  ·  desktop: look at it and click, G starts",
        "Tugmani bosing yoki unga yo‘naltiring  ·  kompyuterda: qarab bosing, G boshlaydi");
    public static readonly HudString Paint = new HudString("PAINT", "BO‘YOQ");
    public static readonly HudString Wheels = new HudString("WHEELS", "G‘ILDIRAKLAR");
    public static readonly HudString Package = new HudString("PACKAGE", "PAKET");
    public static readonly HudString Mode = new HudString("DRIVING MODE", "HAYDASH REJIMI");
    public static readonly HudString Included = new HudString("Included", "Narxda bor");
    public static readonly HudString From = new HudString("From {0}", "{0} dan");
    public static readonly HudString Total = new HudString("Your car {0}", "Sizning avtomobil {0}");
    public static readonly HudString OfferLine = new HudString("Personal offer −{0} %: {1}  ·  {2} left",
        "Shaxsiy taklif −{0} %: {1}  ·  {2} qoldi");
    public static readonly HudString Fiction = new HudString("Aurelle is a fictional brand. Demo prices: nothing is sold.",
        "Aurelle xayoliy brend. Namunaviy narxlar: hech narsa sotilmaydi.");

    public static readonly HudString[] PaintNames =
    {
        new HudString("Carmine Red", "Karmin qizil"), new HudString("Onyx Black", "Oniks qora"),
        new HudString("Glacier White", "Muzlik oq"), new HudString("Liquid Gold", "Suyuq oltin"),
        new HudString("Midnight Sapphire", "Tungi safir")
    };
    public static readonly HudString[] WheelNames =
    {
        new HudString("20\" Aero, gloss black", "20\" Aero, yaltiroq qora"),
        new HudString("20\" Machined two-tone", "20\" Ikki rangli, jilolangan"),
        new HudString("21\" Forged bronze", "21\" Bolg‘alangan bronza")
    };
    public static readonly HudString[] PackageNames =
    {
        new HudString("Essential", "Asosiy"), new HudString("Comfort", "Qulaylik"), new HudString("Signature", "Signature")
    };
    public static readonly HudString[] PackageNotes =
    {
        new HudString("Heated seats, LED lights", "Isitiladigan o‘rindiqlar, LED"),
        new HudString("+ Air suspension, 360° camera", "+ Pnevmatik osma, 360° kamera"),
        new HudString("+ Massage seats, 21 speakers", "+ Massaj o‘rindiqlari, 21 karnay")
    };

    // The gaze offer.
    public static readonly HudString OfferEyebrow = new HudString("PERSONAL OFFER", "SHAXSIY TAKLIF");
    public static readonly HudString OfferTitle = new HudString("Just for you: −{0} % for {1} minutes",
        "Faqat siz uchun: {1} daqiqaga −{0} %");
    public static readonly HudString OfferLooked = new HudString("You looked at it for {0} seconds.",
        "Siz unga {0} soniya qaradingiz.");
    public static readonly HudString OfferPrice = new HudString("{0} instead of {1}", "{1} o‘rniga {0}");
    public static readonly HudString OfferEnds = new HudString("Offer ends in", "Taklif tugashiga");
    public static readonly HudString OfferExpired = new HudString("Offer expired", "Taklif muddati tugadi");
    public static readonly HudString Close = new HudString("Close", "Yopish");

    // The debrief.
    public static readonly HudString DebriefEyebrow = new HudString("BEHIND THE SCENES", "PARDA ORTIDA");
    public static readonly HudString DebriefTitle = new HudString("Three dark patterns were used on you",
        "Sizga uchta manipulyativ usul (dark patterns) qo‘llandi");
    public static readonly HudString SocialName = new HudString("1  Social proof on the street", "1  Ko‘chadagi ijtimoiy isbot");
    public static readonly HudString SocialNumbers = new HudString(
        "Pedestrians who admired your car: {0}; photos they took: {1}. Every one of them was scripted.",
        "{0} nafar piyoda avtomobilingizga havas bilan qaradi, {1} nafari suratga oldi. Hammasi oldindan yozilgan.");
    public static readonly HudString SocialNone = new HudString(
        "Drive past people on the street: they turn, stop, point and take photos, all by script.",
        "Ko‘chada odamlar yonidan o‘ting: ular buriladi, to‘xtaydi, ko‘rsatadi va suratga oladi, hammasi skript bo‘yicha.");
    public static readonly HudString SocialHow = new HudString(
        "Recognise it: a crowd that reacts on cue. Ask yourself: would they react the same to any car?",
        "Qanday tanish mumkin: olomon buyruq bilan munosabat bildiradi. O‘zingizdan so‘rang: ular har qanday avtomobilga ham shunday qarardimi?");
    public static readonly HudString GazeName = new HudString("2  A \"personal\" offer from your gaze", "2  Nigohingizdan \"shaxsiy\" taklif");
    public static readonly HudString GazeNumbers = new HudString(
        "You looked at the {0} for {1} s, then the offer with a countdown appeared. Everyone gets it after {2} s.",
        "Siz {0} avtomobiliga {1} soniya qaradingiz, so‘ng teskari sanoqli taklif chiqdi. Uni {2} soniyadan keyin hamma oladi.");
    public static readonly HudString GazeNone = new HudString(
        "You looked at Aurelle cars for {0} s so far; the offer appears at {1} s.",
        "Siz hozircha Aurelle avtomobillariga {0} soniya qaradingiz; taklif {1} soniyada chiqadi.");
    public static readonly HudString GazeHow = new HudString(
        "Recognise it: an offer that knows what you looked at, with a timer. Ask: what is the price without the countdown?",
        "Qanday tanish mumkin: nimaga qaraganingizni biladigan, taymerli taklif. So‘rang: sanoqsiz narx qancha?");
    public static readonly HudString HapticName = new HudString("3  Rewarding haptics in the configurator",
        "3  Konfiguratordagi rag‘batlantiruvchi tebranish");
    public static readonly HudString HapticNumbers = new HudString(
        "Expensive choices rewarded with vibration, a chime and warm light: {0}; cheap ones with a dry click only: {1}. Your options: +{2}.",
        "{0} ta qimmat tanlov tebranish, yoqimli ovoz va iliq yorug‘lik bilan rag‘batlantirildi; {1} ta arzon tanlov quruq chertish oldi. Opsiyalaringiz: +{2}.");
    public static readonly HudString HapticHow = new HudString(
        "Recognise it: pleasant feedback only for the pricey option. Ask: would I choose it with the sound and vibration off?",
        "Qanday tanish mumkin: yoqimli javob faqat qimmat variantga. So‘rang: ovoz va tebranishsiz ham shuni tanlarmidim?");
    public static readonly HudString HonestOff = new HudString(
        "Honest mode in Options turns all three off. Nothing is stored after this visit.",
        "Sozlamalardagi halol rejim uchchalasini o‘chiradi. Tashrifdan keyin hech narsa saqlanmaydi.");
    public static readonly HudString HonestOn = new HudString(
        "Honest mode is on: none of the three acts now. Nothing is stored after this visit.",
        "Halol rejim yoqilgan: hozir ularning hech biri ishlamaydi. Tashrifdan keyin hech narsa saqlanmaydi.");

    public static string Get(HudString s) => s.Get(DarkPatternsSession.Uzbek);
}
