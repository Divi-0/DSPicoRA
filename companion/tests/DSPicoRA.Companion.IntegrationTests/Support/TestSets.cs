namespace DSPicoRA.Companion.IntegrationTests.Support;

/// <summary>Game data as the server's <c>r=achievementsets</c> sends it. Console 18 is the DS; RA addresses are
/// offsets into main RAM (DS address 0x02000000 + offset).</summary>
public static class TestSets
{
    /// <summary>
    /// Two plain achievements and a rich presence line that reads the coin counter at 0x02000200:
    /// 101 "First Steps" when 0x02000001 = 3 and 0x02000002 = 7; 102 "Coin Hoarder" when 0x02000010 = 5.
    /// </summary>
    public static string TwoAchievements(string serverUrl) => $$"""
        {"Success":true,"GameId":18672,"Title":"Test Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "RichPresenceGameId":18672,"RichPresencePatch":"Display:\r\nCoins @Number(0x 0200)",
         "Sets":[{"AchievementSetId":1,"GameId":18672,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":101,"Title":"First Steps","Description":"two bytes line up","Flags":3,"Points":5,"MemAddr":"0xH0001=3_0xH0002=7",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1},
           {"ID":102,"Title":"Coin Hoarder","Description":"one byte","Flags":3,"Points":10,"MemAddr":"0xH0010=5",
            "Author":"t","BadgeName":"00002","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// 101 "Two Steps": 0x02000050 goes from 0 to 1 twice (hits on the step, AndNext with the delta). Progress rcheevos
    /// keeps between the steps, and loses when its runtime is reset.
    /// </summary>
    public static string TwoSteps(string serverUrl) => $$"""
        {"Success":true,"GameId":18672,"Title":"Test Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "RichPresenceGameId":18672,"RichPresencePatch":"Display:\r\nCoins @Number(0x 0200)",
         "Sets":[{"AchievementSetId":1,"GameId":18672,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":101,"Title":"Two Steps","Description":"0 to 1, twice","Flags":3,"Points":5,"MemAddr":"N:0xH0050=1_d0xH0050=0.2.",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// 701 "Blink" when 0x02000060 goes from 0 to 1: a flag a game may hold for a single frame (a hit window during a
    /// load, say), which only an evaluation of every frame sees.
    /// </summary>
    public static string OneFrameFlag(string serverUrl) => $$"""
        {"Success":true,"GameId":18672,"Title":"Test Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "RichPresenceGameId":18672,"RichPresencePatch":"Display:\r\nCoins @Number(0x 0200)",
         "Sets":[{"AchievementSetId":1,"GameId":18672,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":701,"Title":"Blink","Description":"one frame","Flags":3,"Points":5,"MemAddr":"0xH0060=1_d0xH0060=0",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// One achievement for each way of reading memory. The chains start at the pointer at 0x02001000; each level masks
    /// the DS address it reads with 33554431 (0x1FFFFFF) to get an RA offset.
    /// 101 "Plain" when 0x02000001 = 3 and 0x02000002 = 7;
    /// 102 "Chain" (progression, with rarities) when the byte at [0x02001000] + 0x10 = 5;
    /// 103 "Chain2" when the 16 bits at [[0x02001000] + 0x20] + 0x08 = 1234;
    /// 104 "Delta" when 0x02000100 goes from 0 to 1.
    /// </summary>
    public static string PointerChains(string serverUrl) => $$"""
        {"Success":true,"GameId":18672,"Title":"Test Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "RichPresenceGameId":18672,"RichPresencePatch":"Display:\r\nCoins @Number(0x 0200)",
         "Sets":[{"AchievementSetId":1,"GameId":18672,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":101,"Title":"Plain","Description":"two bytes","Flags":3,"Points":5,"MemAddr":"0xH0001=3_0xH0002=7",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1},
           {"ID":102,"Title":"Chain","Description":"one level","Flags":3,"Points":10,"Type":"progression",
            "Rarity":12.5,"RarityHardcore":3.25,"MemAddr":"I:0xX1000&33554431_0xH0010=5","Author":"t","BadgeName":"00002","Created":1,"Modified":1},
           {"ID":103,"Title":"Chain2","Description":"two levels","Flags":3,"Points":25,
            "MemAddr":"I:0xX1000&33554431_I:0xX0020&33554431_0x 0008=1234","Author":"t","BadgeName":"00003","Created":1,"Modified":1},
           {"ID":104,"Title":"Delta","Description":"0 to 1","Flags":3,"Points":1,"MemAddr":"0xH0100=1_d0xH0100=0",
            "Author":"t","BadgeName":"00004","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// A pointer the watch plan can't follow (XOR, which the stub doesn't do), so rcheevos reads behind it where the DS
    /// sends nothing until the engine learns the read: 801 "Xor" when the byte at ([0x02001000] ^ 0x100) + 0x10 is 5,
    /// the pointer an RA offset. The rich presence "Coins n" reads 0x02000200 (16 bits).
    /// </summary>
    public static string UnfollowedPointer(string serverUrl) => $$"""
        {"Success":true,"GameId":18675,"Title":"Xor Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "RichPresenceGameId":18675,"RichPresencePatch":"Display:\r\nCoins @Number(0x 0200)",
         "Sets":[{"AchievementSetId":4,"GameId":18675,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":801,"Title":"Xor","Description":"behind a pointer the stub can't follow","Flags":3,"Points":5,
            "MemAddr":"I:0xX1000^256_0xH0010=5","Author":"t","BadgeName":"00001","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// A pointer read with 16 bits, written as Pokémon HeartGold's set writes it (<c>I:0x000ba8=0xH0</c>): rcheevos adds
    /// only the pointer's low half. 901 "Half" when the 16 bits at [0x02000BA8] (16 bits) + 0x1D129C are 1234.
    /// </summary>
    public static string SixteenBitPointer(string serverUrl) => $$"""
        {"Success":true,"GameId":18677,"Title":"Half Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":6,"GameId":18677,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":901,"Title":"Half","Description":"behind a pointer read with 16 bits","Flags":3,"Points":5,
            "MemAddr":"I:0x000ba8=0xH0_0x1d129c=1234","Author":"t","BadgeName":"00001","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// Reads behind a pointer's delta (<c>I:d0xW001000</c>, as Pokémon HeartGold's set reads [0xBA8] some 1,400 times):
    /// rcheevos follows the pointer's value of the sample before. 951 "Before" when the byte at that pointer + 0x10 is 5;
    /// 952 "Two Before" two levels deep, each pointer read with its delta (<c>I:d0xW001000_I:d0xW000020</c>, as HeartGold
    /// reads [[0xBA8] + 0x20]), when the byte 0x30 behind the inner one is 7; 953 "Two Now" the same chain read plainly,
    /// when the byte 0x40 behind it is 3. <paramref name="fillers"/> plain reads make the list long enough for several
    /// groups.
    /// </summary>
    public static string DeltaPointer(string serverUrl, int fillers) => $$"""
        {"Success":true,"GameId":18679,"Title":"Delta Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":8,"GameId":18679,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":951,"Title":"Before","Description":"behind the pointer's delta","Flags":3,"Points":5,
            "MemAddr":"{{string.Concat(Enumerable.Range(0, 30).Select(i => $"I:d0xW001000_0xX{0x20 + 4 * i:x6}!=305419896_"))}}I:d0xW001000_0xH000010=5",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1},
           {"ID":952,"Title":"Two Before","Description":"two levels behind the pointers' deltas","Flags":3,"Points":5,
            "MemAddr":"I:d0xW001000_I:d0xW000020_d0xH000030=7","Author":"t","BadgeName":"00001","Created":1,"Modified":1},
           {"ID":953,"Title":"Two Now","Description":"two levels behind the pointers","Flags":3,"Points":5,
            "MemAddr":"I:0xW001000_I:0xW000020_0xH000040=3","Author":"t","BadgeName":"00001","Created":1,"Modified":1}
           {{string.Concat(Enumerable.Range(0, fillers).Select(i => $$"""
           ,{"ID":{{700 + i}},"Title":"Filler {{i}}","Description":"never","Flags":3,"Points":1,
            "MemAddr":"0xX{{0x100 + 64 * i:X4}}=305419896","Author":"t","BadgeName":"00003","Created":1,"Modified":1}
           """))}}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// One achievement 401 "Scattered" with <paramref name="reads"/> chain reads behind the pointer at 0x02001000,
    /// <paramref name="spacing"/> bytes apart: the watch list needs one base entry plus one entry per read, unless the
    /// planner closes the gaps to fit a long list (it closes up to 64 bytes). Read i (from 1) is at +spacing·i and must
    /// be 1; <paramref name="size"/> is its rcheevos size letter (H = 8 bits, X = 32 bits).
    /// </summary>
    public static string ManyChainReads(string serverUrl, int reads, char size = 'H', int spacing = 16) => $$"""
        {"Success":true,"GameId":18674,"Title":"Pointer Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":3,"GameId":18674,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":401,"Title":"Scattered","Description":"many reads","Flags":3,"Points":5,
            "MemAddr":"{{string.Join("_", Enumerable.Range(1, reads).Select(i => $"I:0xX1000&33554431_0x{size}{i * spacing:X4}=1"))}}",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// A set too big for one packet, shaped like the checks real sets make: <paramref name="fillers"/> achievements 700,
    /// 701, … that each read 32 bits at 0x02000100 + 64·i (never true), so the smallest units fill group 0 and the rest
    /// rotate; and two of 8 bytes each:
    /// 601 "Found" when the 32 bits at 0x02009000 go from 0 to 1 while the state at 0x02000020 is 1 and was 1 the
    /// frame before (a game in progress, not one loading its save);
    /// 602 "Held" when 0x02009100 is 1 for 120 frames (and 0x02009200 is 0).
    /// </summary>
    public static string GuardedFlagAmongMany(string serverUrl, int fillers) => $$"""
        {"Success":true,"GameId":18676,"Title":"Save Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":4,"GameId":18676,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":601,"Title":"Found","Description":"flag set in game","Flags":3,"Points":5,
            "MemAddr":"0xX0020=1_d0xX0020=1_0xX9000=1_d0xX9000=0","Author":"t","BadgeName":"00001","Created":1,"Modified":1},
           {"ID":602,"Title":"Held","Description":"two seconds","Flags":3,"Points":5,
            "MemAddr":"0xX9100=1.120._0xX9200=0","Author":"t","BadgeName":"00002","Created":1,"Modified":1}
           {{string.Concat(Enumerable.Range(0, fillers).Select(i => $$"""
           ,{"ID":{{700 + i}},"Title":"Filler {{i}}","Description":"never","Flags":3,"Points":1,
            "MemAddr":"0xX{{0x100 + 64 * i:X4}}=305419896","Author":"t","BadgeName":"00003","Created":1,"Modified":1}
           """))}}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// An achievement whose reads behind a pointer don't fit one group, among <paramref name="fillers"/> achievements 700,
    /// 701, … of 4 bytes as in <see cref="GuardedFlagAmongMany"/>: P = the pointer at 0x02001000 (24 bits); 902 "Wide"
    /// when the 32 bits at P + 0x10 + 4·i (i = 0 to 139) aren't 0x12345678, the byte at P + 0x10 is 7 and the byte at
    /// P + 0x23C is 7 (560 bytes behind P, more than a group holds: its reads come in two groups).
    /// </summary>
    public static string SplitUnitBehindAPointer(string serverUrl, int fillers) => $$"""
        {"Success":true,"GameId":18678,"Title":"Wide Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":7,"GameId":18678,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":902,"Title":"Wide","Description":"reads in two groups","Flags":3,"Points":5,
            "MemAddr":"{{string.Concat(Enumerable.Range(0, 140).Select(i => $"I:0xW001000_0xX{0x10 + 4 * i:x6}!=305419896_"))}}I:0xW001000_0xH000010=7_I:0xW001000_0xH00023c=7",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1}
           {{string.Concat(Enumerable.Range(0, fillers).Select(i => $$"""
           ,{"ID":{{700 + i}},"Title":"Filler {{i}}","Description":"never","Flags":3,"Points":1,
            "MemAddr":"0xX{{0x100 + 64 * i:X4}}=305419896","Author":"t","BadgeName":"00003","Created":1,"Modified":1}
           """))}}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// Rich presence that reads behind a pointer only an achievement reads otherwise, in a set of several groups (as
    /// Pokémon SoulSilver's battle line): P = the pointer at 0x02001000 (24 bits); 901 "Behind" when the 32 bits at
    /// P + 0x10 are 7 and those at P + 0x18 are 0 (too big for group 0, which <paramref name="fillers"/> achievements
    /// 700, 701, … of 4 bytes fill, as in <see cref="GuardedFlagAmongMany"/>); the rich presence "HP n", n the byte at
    /// P + 0x20.
    /// </summary>
    public static string RichPresenceBehindAPointer(string serverUrl, int fillers) => $$"""
        {"Success":true,"GameId":18677,"Title":"Battle Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "RichPresenceGameId":18677,"RichPresencePatch":"Display:\r\nHP @Number(I:0xW001000_M:0xH000020)",
         "Sets":[{"AchievementSetId":6,"GameId":18677,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":901,"Title":"Behind","Description":"behind the pointer","Flags":3,"Points":5,
            "MemAddr":"I:0xW001000_0xX000010=7_I:0xW001000_0xX000018=0","Author":"t","BadgeName":"00001","Created":1,"Modified":1}
           {{string.Concat(Enumerable.Range(0, fillers).Select(i => $$"""
           ,{"ID":{{700 + i}},"Title":"Filler {{i}}","Description":"never","Flags":3,"Points":1,
            "MemAddr":"0xX{{0x100 + 64 * i:X4}}=305419896","Author":"t","BadgeName":"00003","Created":1,"Modified":1}
           """))}}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// Pokémon SoulSilver's Pokéathlon leaderboards: a pointer plus a value behind that same pointer. With P as in
    /// <see cref="IndexedPointers"/> (entry I of the table), Q = [P + 0x18] (24 bits); 504 "Offset" when the byte at
    /// Q + [Q + 0x210] (32 bits) + 0x208 = 3.
    /// </summary>
    public static string PointerPlusValueBehindIt(string serverUrl) => $$"""
        {"Success":true,"GameId":18676,"Title":"Offset Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":5,"GameId":18676,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":504,"Title":"Offset","Description":"pointer plus the value behind it","Flags":3,"Points":5,
            "MemAddr":"I:0xW001000_A:0xH000008*4_I:0xW001000_K:0xW000004_I:{recall}_I:0xW000000_K:0xW000018_A:{recall}_I:{recall}_K:0xX000210_I:{recall}_0xH000208=3",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// Pointers written with Remember/Recall, as Pokémon SoulSilver's set does. All start at the pointer at 0x02001000,
    /// read as 24 bits (that drops the DS address's 0x02000000 and leaves an RA address); call its target S.
    /// 501 "Slot" when the byte at P + 0x10 = 7, where P is entry I of the pointer table at [S + 4] (24 bits each,
    /// 4 bytes apart) and I is the byte at S + 8;
    /// 502 "Recalled" when the byte at [S + 0xC] + 0x20 = 9 (a chain through K: and {recall});
    /// 503 "Moved" when the byte at [S + 0xC] + 0x30 = 5 (K: adds 16 to the pointer).
    /// </summary>
    public static string IndexedPointers(string serverUrl) => $$"""
        {"Success":true,"GameId":18675,"Title":"Table Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":4,"GameId":18675,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":501,"Title":"Slot","Description":"table entry","Flags":3,"Points":5,
            "MemAddr":"I:0xW001000_A:0xH000008*4_I:0xW001000_K:0xW000004_I:{recall}_I:0xW000000_0xH000010=7",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1},
           {"ID":502,"Title":"Recalled","Description":"recall chain","Flags":3,"Points":5,
            "MemAddr":"I:0xW001000_K:0xW00000c_I:{recall}_0xH000020=9","Author":"t","BadgeName":"00002","Created":1,"Modified":1},
           {"ID":503,"Title":"Moved","Description":"recall plus 16","Flags":3,"Points":5,
            "MemAddr":"I:0xW001000_K:0xW00000c+16_I:{recall}_0xH000020=5","Author":"t","BadgeName":"00003","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// ResetIfs behind pointers that are still null, like Super Monkey Ball's "Monkey Warrior": 601 "Steady" unlocks after
    /// the byte at 0x02000050 was 1 for 3 frames, reset while the byte at [0x02000060] + 0x10 is 0 (the pointer read as 24
    /// bits, an RA address). With the pointer at 0, that byte is 0x02000010, which on an emulator is the game's code.
    /// 602 "Steady Twice" the same with a second pointer at [0x02000064] + 0x20, read from the game's code when the first
    /// is 0: the byte behind it is [[0x02000064] + 0x20] + 0x10 (the second pointer read as 32 bits, so a code word leads
    /// outside the DS map, where an emulator reads 0). 603 "Steady Masked" reads its second pointer at [0x02000068] + 0x24
    /// with "&amp; 0x1FFFFFF", so a word there that looks like a DS pointer leads back into RAM.
    /// </summary>
    public static string ResetBehindNullPointer(string serverUrl) => $$"""
        {"Success":true,"GameId":18676,"Title":"Null Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":5,"GameId":18676,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":601,"Title":"Steady","Description":"three frames, reset behind a pointer","Flags":3,"Points":5,
            "MemAddr":"0xH000050=1.3._I:0xW000060_R:0xH000010=0","Author":"t","BadgeName":"00001","Created":1,"Modified":1},
           {"ID":602,"Title":"Steady Twice","Description":"three frames, reset behind two pointers","Flags":3,"Points":5,
            "MemAddr":"0xH000050=1.3._I:0xW000064_I:0xX000020_R:0xH000010=0","Author":"t","BadgeName":"00002","Created":1,"Modified":1},
           {"ID":603,"Title":"Steady Masked","Description":"three frames, reset behind a masked second pointer","Flags":3,"Points":5,
            "MemAddr":"0xH000050=1.3._I:0xW000068_I:0xX000024&33554431_R:0xH000010=0","Author":"t","BadgeName":"00003","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// A set as the server sends it to a client it takes no hardcore unlocks from: with its "Unknown Emulator" notice, a
    /// pseudo-achievement (id <c>RcAchievement.WarningId</c>) that rc_client "unlocks" after 30 frames, as it did about
    /// 5 s in on hardware.
    /// </summary>
    public static string WithUnknownEmulatorNotice(string setJson) => setJson.Replace("\"Achievements\":[", """
        "Achievements":[
         {"ID":101000001,"Title":"Warning: Unknown Emulator","Description":"Hardcore unlocks cannot be earned using this emulator.",
          "Flags":3,"Points":0,"MemAddr":"0xH0000=0.30.","Author":"","BadgeName":"00000","Created":1,"Modified":1},
        """);

    /// <summary>
    /// 801 "No Hits" with a trigger condition: its challenge indicator shows while 0x02000070 = 1 and it waits for
    /// 0x02000071 = 1.
    /// </summary>
    public static string Challenge(string serverUrl) => $$"""
        {"Success":true,"GameId":18672,"Title":"Test Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "RichPresenceGameId":18672,"RichPresencePatch":"Display:\r\nCoins @Number(0x 0200)",
         "Sets":[{"AchievementSetId":1,"GameId":18672,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":801,"Title":"No Hits","Description":"to the end","Flags":3,"Points":5,"MemAddr":"0xH0070=1_T:0xH0071=1",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1}
          ],
          "Leaderboards":[]}]}
        """;

    /// <summary>
    /// A Measured achievement (201 "Collector": 0x02000300 counts to 10) and three leaderboards: 301 "Best Time" (TIME,
    /// lower is better), 302 "High Score" (SCORE) and 303 "Secret", which the server hides.
    /// </summary>
    public static string Leaderboards(string serverUrl) => $$"""
        {"Success":true,"GameId":18673,"Title":"Board Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":2,"GameId":18673,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":201,"Title":"Collector","Description":"ten of them","Flags":3,"Points":5,"MemAddr":"M:0xH0300=10",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1}
          ],
          "Leaderboards":[
           {"ID":301,"Title":"Best Time","Description":"fast","Mem":"STA:0xH0400=1::CAN:0xH0400=2::SUB:0xH0400=3::VAL:0xH0401",
            "Format":"TIME","LowerIsBetter":true},
           {"ID":302,"Title":"High Score","Description":"many","Mem":"STA:0xH0410=1::CAN:0xH0410=2::SUB:0xH0410=3::VAL:0xH0411",
            "Format":"SCORE","LowerIsBetter":false},
           {"ID":303,"Title":"Secret","Description":"hidden","Mem":"STA:0xH0420=1::CAN:0xH0420=2::SUB:0xH0420=3::VAL:0xH0421",
            "Format":"SCORE","Hidden":true}
          ]}]}
        """;

    /// <summary>
    /// <see cref="TwoAchievements"/> (set 1: 101 "First Steps", 102 "Coin Hoarder", 15 points) with one leaderboard 311,
    /// and a bonus subset the same hash loads: set 7 "Bonus Stage", its own RA game 18690, with 701 "Bonus Coin" (20
    /// points) when 0x02000030 = 1 and leaderboard 312. The rates make the engine ask each set's player count.
    /// </summary>
    public static string WithBonusSubset(string serverUrl) => $$"""
        {"Success":true,"GameId":18672,"Title":"Test Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "RichPresenceGameId":18672,"RichPresencePatch":"Display:\r\nCoins @Number(0x 0200)",
         "Sets":[{"AchievementSetId":1,"GameId":18672,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":101,"Title":"First Steps","Description":"two bytes line up","Flags":3,"Points":5,"MemAddr":"0xH0001=3_0xH0002=7",
            "Rarity":50,"RarityHardcore":25,"Author":"t","BadgeName":"00001","Created":1,"Modified":1},
           {"ID":102,"Title":"Coin Hoarder","Description":"one byte","Flags":3,"Points":10,"MemAddr":"0xH0010=5",
            "Rarity":25,"RarityHardcore":10,"Author":"t","BadgeName":"00002","Created":1,"Modified":1}
          ],
          "Leaderboards":[
           {"ID":311,"Title":"Base Board","Description":"base","Mem":"STA:0xH0400=1::CAN:0xH0400=2::SUB:0xH0400=3::VAL:0xH0401",
            "Format":"SCORE","LowerIsBetter":false}
          ]},
          {"AchievementSetId":7,"GameId":18690,"Title":"Bonus Stage","Type":"bonus","ImageIconUrl":"{{serverUrl}}/Images/000007.png",
          "Achievements":[
           {"ID":701,"Title":"Bonus Coin","Description":"the bonus byte","Flags":3,"Points":20,"MemAddr":"0xH0030=1",
            "Rarity":10,"RarityHardcore":5,"Author":"t","BadgeName":"00007","Created":1,"Modified":1}
          ],
          "Leaderboards":[
           {"ID":312,"Title":"Bonus Board","Description":"bonus","Mem":"STA:0xH0410=1::CAN:0xH0410=2::SUB:0xH0410=3::VAL:0xH0411",
            "Format":"SCORE","LowerIsBetter":false}
          ]}]}
        """;
}
