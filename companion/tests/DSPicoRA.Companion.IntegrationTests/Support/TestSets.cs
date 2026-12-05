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
    /// One achievement 401 "Scattered" with <paramref name="reads"/> chain reads behind the pointer at 0x02001000, 16
    /// bytes apart so none merge: the watch list needs one base entry plus one entry per read.
    /// </summary>
    public static string ManyChainReads(string serverUrl, int reads) => $$"""
        {"Success":true,"GameId":18674,"Title":"Pointer Game","ConsoleId":18,"ImageIconUrl":"{{serverUrl}}/Images/000001.png",
         "Sets":[{"AchievementSetId":3,"GameId":18674,"Title":null,"Type":"core","ImageIconUrl":"{{serverUrl}}/Images/000001.png",
          "Achievements":[
           {"ID":401,"Title":"Scattered","Description":"many reads","Flags":3,"Points":5,
            "MemAddr":"{{string.Join("_", Enumerable.Range(1, reads).Select(i => $"I:0xX1000&33554431_0xH{i * 16:X4}=1"))}}",
            "Author":"t","BadgeName":"00001","Created":1,"Modified":1}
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
}
