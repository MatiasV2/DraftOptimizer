using DraftOptimizer.Core;
using System.Text.Json.Nodes;

static class BuildQualityTests
{
    public static async Task RunAsync(Action<bool, string> check, Dataset data, string leagueRoot)
    {
        var ranked = BuildItemConfidence.Rank("item1", [(1,.54,10000),(2,.58,200),(3,.99,20),(4,.535,10000),(5,.40,10000)]);
        check(ranked[0].ItemId == 1 && ranked.Any(x => x.ItemId == 4) && ranked.Count == 4 && ranked.All(x => x.ItemId != 3), "Objetos se ordenan por Wilson 99%, con cuatro alternativas elegibles y sin muestras <200");
        check(ranked.Zip(ranked.Skip(1)).All(x => x.First.ConfidenceLower >= x.Second.ConfidenceLower), "Alternativas mantienen orden conservador descendente");
        check(BuildItemConfidence.Rank("item2", [(7,double.NaN,1000),(8,1.1,1000),(9,.5,199)]).Count == 0, "Estadísticas inválidas no generan recomendaciones de compra");
        var alternatives = new (int Id, double Winrate, int Games)[] { (3041,.60,1000),(2,.56,1000),(3,.52,1000),(4,.48,1000),(5,.44,1000),(6,.40,1000) };
        check(BuildItemConfidence.Rank("item2", alternatives).Select(x => x.ItemId).SequenceEqual([3041,2,3,4,5]),
            "Mejai añade una alternativa al bloque de compra");
        check(BuildItemConfidence.Rank("item2", [(1,.50,1000),(2,.50,100),(3,.48,90),(4,.45,80)], fillFromSmallSamples: true).Count == 4,
            "Las muestras pequeñas completan cuatro opciones cuando faltan alternativas con confianza");
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","LolalyticsBuildD2.json")))!;
        var profile = LolalyticsProvider.ParseSummary(fixture["summary"]!,103,Role.Middle,"16.22",fixture["details"]);
        data.Validate(profile);
        var paths = data.Choices("runePathData").Select(path => path.Id).ToArray();
        var primaryPath = profile.PrimaryStyleId;
        var secondaryPath = profile.SubStyleId;
        var keystone = data.Runes(primaryPath, 0).First();
        var competingKeystone = paths.Where(path => path != primaryPath).SelectMany(path => data.Runes(path, 0)).First();
        var overview = new JsonObject
        {
            [keystone.Id.ToString()] = JsonNode.Parse("[[35,54,12000]]"),
            [competingKeystone.Id.ToString()] = JsonNode.Parse("[[2,61,200]]")
        };
        check(LolalyticsProvider.SelectKeystone(data, overview) == (primaryPath, keystone),
            "Las piedras angulares se comparan entre todas las ramas por Wilson, no por winrate bruto");
        var filteredRuneStats = new JsonObject { [keystone.Id.ToString()] = JsonNode.Parse("[[100,54,12000]]") };
        foreach (var slot in Enumerable.Range(1, 3))
        {
            foreach (var rune in data.Runes(primaryPath, slot))
                filteredRuneStats[rune.Id.ToString()] = JsonNode.Parse("[[50,54,6000]]");
            foreach (var rune in data.Runes(secondaryPath, slot))
                filteredRuneStats[rune.Id.ToString()] = JsonNode.Parse("[[0,0,0],[50,54,6000]]");
        }
        foreach (var slot in Enumerable.Range(0, 3))
        {
            var shard = data.Shards(slot).First();
            filteredRuneStats[shard.Id.ToString() + (slot == 1 ? "f" : "")] = JsonNode.Parse("[[50,54,6000]]");
        }
        var assembled = LolalyticsProvider.AssembleRunePage(data, profile, primaryPath, keystone.Id, filteredRuneStats);
        check(assembled.Perks.Length == 9 && assembled.Perks[0] == keystone.Id &&
            assembled.Perks.Skip(4).Take(2).Select(data.RuneSlot).Distinct().Count() == 2 &&
            assembled.SubStyleId == secondaryPath && assembled.Id != profile.Id && assembled.Blocks.Count == profile.Blocks.Count,
            "La página experimental completa las nueve runas válidas y conserva los objetos del perfil base");
        filteredRuneStats[competingKeystone.Id.ToString()] = overview[competingKeystone.Id.ToString()]!.DeepClone();
        try
        {
            LolalyticsProvider.AssembleRunePage(data, profile, primaryPath, keystone.Id, filteredRuneStats);
            check(false, "Rechaza muestras de otras piedras angulares en la respuesta filtrada");
        }
        catch (InvalidDataException) { check(true, "Rechaza muestras de otras piedras angulares en la respuesta filtrada"); }

        var expandedDetails = fixture["details"]!.DeepClone();
        expandedDetails["earlyItem"] = JsonNode.Parse("[[1052,55,0,1000],[2003,50,0,200],[3089,90,0,100],[3020,60,0,1000],[1082,60,0,199]]");
        // Exclude every candidate in the source tables, including those not selected for display.
        expandedDetails["item1"]!.AsArray().Add(JsonNode.Parse("[3089,20,0,1]"));
        expandedDetails["boots"]!.AsArray().Add(JsonNode.Parse("[3020,60,0,1000]"));
        expandedDetails["winningItem"] = JsonNode.Parse("[[3089,99,0,100],[3157,50,0,10000],[3135,49,0,1000],[3116,45,0,1000],[3102,40,0,1],[3041,98,0,100]]");
        var packDetails = expandedDetails.DeepClone();
        packDetails["itemSets"] = JsonNode.Parse("""
            {
              "itemSet3": [["3118_3100_4645",100,40],["3100_3118_4645",500,300],["3118_4645_3100",400,220],["3157_3118_3100",1,1],
                           ["3041_3118_3100",1000,990],["3118_3041_3100",1000,990],["3118_3100_3041",1000,990]],
              "itemSet4": [["3118_3100_4645_3041",400,320]],
              "itemSet5": [["3118_3100_4645_3157_3089",100,90]],
              "itemBootSet3": [["3020_3118_3100",1000,990]]
            }
            """);
        packDetails["winningItem"] = JsonNode.Parse("[[3118,95,0,800],[3100,90,0,600],[3089,80,0,500]]");
        var packProfile = LolalyticsProvider.ParseSummary(fixture["summary"]!, 103, Role.Middle, "16.22", packDetails);
        var packs = packProfile.Blocks.Where(block => block.Name.StartsWith("Build ")).ToList();
        check(packs.Count == 3 && packs[0].Items.SequenceEqual([3118,3100,4645]) &&
            packs[0].Name == $"Build 1 - Confianza {WinrateConfidence.Wilson(450,600).Lower:P2}" &&
            packProfile.Blocks.Any(block => block.Name == "Botas - Maxear Q > W > E") &&
            packs[1].Items.SequenceEqual([3100,3118,4645]) && packs[2].Items.SequenceEqual([3118,4645,3100]) &&
            !packProfile.Blocks.Any(block => block.Name.StartsWith("Objeto ")) &&
            packProfile.Blocks.Last().Name == "Objetos ganadores · después del trío",
            "Los tríos 3+ suman partidas por orden de compra y eligen los tres mejores por Wilson sin botas");
        check(packProfile.Blocks.Last().Items.SequenceEqual([3089]) &&
            packProfile.ItemEvidence.Where(item => item.Slot == "winning").Select(item => item.ItemId).SequenceEqual([3089]),
            "Los objetos presentes en los tres tríos se excluyen de los ganadores aunque cambien de posición");
        var fewerPacks = packDetails.DeepClone();
        fewerPacks["itemSets"]!["itemSet3"]!.AsArray().RemoveAt(2);
        var twoPackProfile = LolalyticsProvider.ParseSummary(fixture["summary"]!, 103, Role.Middle, "16.22", fewerPacks);
        check(twoPackProfile.Blocks.Count(block => block.Name.StartsWith("Build ")) == 2 &&
            twoPackProfile.Blocks.Last().Items.SequenceEqual([3118,3100,3089]),
            "Con solo dos tríos se conservan todos los objetos ganadores elegibles");
        var xayahSets = JsonNode.Parse("""
            {"itemSet3":[["3508_3095_3031",19,17],["3032_6675_3031",16805,10292],
                         ["3095_6675_3031",840,750],["3032_3031_6675",841,505]]}
            """)!.AsObject();
        var supported = LolalyticsProvider.RankPacks(xayahSets).ToList();
        check(supported.Count == 2 && supported.Any(pack => pack.Games == 16805) && supported.Any(pack => pack.Games == 841),
            "Los tríos requieren al menos el 5% de la muestra más frecuente antes de ordenar por Wilson");
        var sparseSets = JsonNode.Parse("""{"itemSet3":[["3508_3095_3031",19,17],["3032_6675_3031",199,199]]}""")!.AsObject();
        check(!LolalyticsProvider.RankPacks(sparseSets).Any(),
            "Con menos de 200 partidas ningún trío se recomienda para completar el listado");

        var expanded = LolalyticsProvider.ParseSummary(fixture["summary"]!,103,Role.Middle,"16.22",expandedDetails);
        data.Validate(expanded);
        var earlyIndex = expanded.Blocks.FindIndex(b => b.Name == "Objetos tempranos");
        var winningIndex = expanded.Blocks.FindIndex(b => b.Name.StartsWith("Objetos ganadores"));
        check(earlyIndex > 0 && expanded.Blocks.Take(earlyIndex).All(b => b.Name.StartsWith("Inicio")) &&
            earlyIndex < expanded.Blocks.FindIndex(b => b.Name.StartsWith("Botas")) &&
            expanded.Blocks[earlyIndex].Items.Order().SequenceEqual(new[] {1052,2003}.Order()),
            "Early items siguen a los iniciales y excluyen todas las alternativas de objeto 1 y botas");
        var winners = expanded.ItemEvidence.Where(x => x.Slot == "winning").ToList();
        check(winningIndex > 0 && expanded.Blocks[winningIndex-1].Name.StartsWith("Objeto 2") &&
            !expanded.Blocks.Any(b => b.Name.StartsWith("Objeto 3") || b.Name.StartsWith("Objeto 4") || b.Name.StartsWith("Objeto 5")) &&
            winners.Select(x => x.ItemId).SequenceEqual([3089, 3041]) &&
            winners.Zip(winners.Skip(1)).All(x => x.First.ConfidenceLower >= x.Second.ConfidenceLower),
            "Winning items siguen al objeto 2 por confianza y respetan el corte estricto del 50%");
        var winningCandidates = new (int Id, double Winrate, int Games)[] {
            (1,.70,10000),(2,.65,10000),(3,.60,10000),(4,.58,10000),(5,.56,10000),
            (6,.54,10000),(7,.40,10000),(8,1,1) };
        check(BuildItemConfidence.RankWinning(winningCandidates).Select(x => x.ItemId).SequenceEqual([1,2,3,4,5,6]),
            "Winning items incluyen todos los candidatos con límite inferior superior al 50%");
        check(BuildItemConfidence.RankWinning(winningCandidates.Select(x => (x.Id,.30,x.Games))).Count == 0,
            "Excluye todos los candidatos por debajo del umbral");
        check(BuildItemConfidence.RankWinning(winningCandidates.Take(3)).Count == 3 &&
            BuildItemConfidence.RankWinning([]).Count == 0,
            "Winning items admiten menos de cinco candidatos y listas vacías");
        var mejaiCandidates = winningCandidates.Select(x => (x.Id == 1 ? 3041 : x.Id, x.Winrate, x.Games));
        check(BuildItemConfidence.RankWinning(mejaiCandidates.Select(x => (x.Item1,x.Item1 == 3041 ? .35 : .30,x.Games))).Count == 0,
            "Mejai sigue el mismo umbral que los demás objetos ganadores");
        var manyItems = expandedDetails.DeepClone();
        var rows = new JsonArray();
        for (int id = 1; id <= 20; id++)
            rows.Add(new JsonArray(id, 60 + id, 0, 10000));
        manyItems["earlyItem"] = rows.DeepClone();
        manyItems["winningItem"] = rows;
        var uncapped = LolalyticsProvider.ParseSummary(fixture["summary"]!, 103, Role.Middle, "16.22", manyItems);
        var expectedIds = Enumerable.Range(1, 20).Reverse();
        check(uncapped.Blocks.Single(b => b.Name == "Objetos tempranos").Items.SequenceEqual(expectedIds) &&
            uncapped.Blocks.Single(b => b.Name.StartsWith("Objetos ganadores")).Items.SequenceEqual(expectedIds),
            "Los bloques tempranos y ganadores incluyen veinte candidatos elegibles en orden de confianza");
        var expandedClone = Json.Read<BuildProfile>(Json.Write(expanded));
        data.Validate(expandedClone);
        check(expandedClone.ItemEvidence.SequenceEqual(expanded.ItemEvidence),
            "Los perfiles conservan la evidencia de early y winning items incluso con una partida");
        var previousEarlySettings = EarlyItemSettings.Current;
        try
        {
            using var remote = System.Text.Json.JsonDocument.Parse("""{"earlyItemPickPercent":{"doubleValue":10},"earlyItemMinimumGames":{"integerValue":"300"}}""");
            var setting = EarlyItemSettings.ReadFirestore(remote.RootElement, previousEarlySettings);
            check(setting.RequiredGames(25000) == 2500 && setting.RequiredGames(1000) == 300,
                "Firestore configura el porcentaje y el piso de partidas de early items sin límite superior");
            EarlyItemSettings.Configure(setting);
            expandedDetails["championGames"] = 10000;
            var filtered = LolalyticsProvider.ParseSummary(fixture["summary"]!,103,Role.Middle,"16.22",expandedDetails);
            check(filtered.Blocks.Single(b => b.Name == "Objetos tempranos").Items.SequenceEqual([1052]) &&
                filtered.ItemEvidence.Where(e => e.Slot == "winning").SequenceEqual(winners),
                "El filtro remoto usa partidas del campeón, incluye el umbral y no cambia los objetos ganadores");
            using var missing = System.Text.Json.JsonDocument.Parse("{}");
            check(EarlyItemSettings.ReadFirestore(missing.RootElement, setting) == setting &&
                Json.Read<EarlyItemFilter>(Json.Write(setting)) == setting,
                "Campos ausentes conservan la configuración anterior y la caché permite restaurarla");
            try { EarlyItemSettings.Configure(new(double.NaN, 200)); check(false,"Rechaza filtros inválidos"); }
            catch (ArgumentOutOfRangeException) { check(EarlyItemSettings.Current == setting,"Rechaza filtros inválidos sin perder el último válido"); }
        }
        finally { EarlyItemSettings.Configure(previousEarlySettings); }
        var noBootsDetails = fixture["details"]!.DeepClone();
        noBootsDetails["boots"]!.AsArray().Insert(0, JsonNode.Parse("[9999,99,0,10000]"));
        var noBoots = LolalyticsProvider.ParseSummary(fixture["summary"]!, 103, Role.Middle, "16.22", noBootsDetails);
        data.Validate(noBoots);
        check(noBoots.Blocks.SelectMany(block => block.Items).All(id => id != 9999) &&
            noBoots.ItemEvidence.All(item => item.ItemId != 9999) &&
            noBoots.Perks.SequenceEqual(profile.Perks) &&
            noBoots.Blocks.Single(block => block.Name.StartsWith("Botas")).Items.Length >= profile.Blocks.Single(block => block.Name.StartsWith("Botas")).Items.Length,
            "La alternativa 9999 de botas no bloquea runas ni desplaza las botas reales de la build");
        check(profile.EarlySkills.SequenceEqual(["W","Q","E"]) && profile.SkillPriority.SequenceEqual(["Q","W","E"]), "Datos D2+ reales distinguen habilidades de nivel 1–3 de prioridad de maxeo");
        check(profile.Blocks[0].Name.Contains("lvl1 W / lvl2 Q / lvl3 E") && profile.Blocks[0].Items.Count(x => x == 2003) == 2, "Título inicial contiene habilidades y conserva cantidades de consumibles");
        check(Enumerable.Range(1,3).All(i => profile.Blocks.Any(b => b.Name.StartsWith($"Objeto {i} · maxear {profile.SkillPriority[i-1]}"))), "Primeros tres objetos muestran prioridad de maxeo correspondiente");
        check(profile.ItemEvidence.Where(x=>x.Slot is not "start").GroupBy(x=>x.Slot).All(g=>g.All(x=>x.Games>=200) && g.Zip(g.Skip(1)).All(pair=>pair.First.ConfidenceLower >= pair.Second.ConfidenceLower)), "La confianza por posición se muestra desde 200 partidas y mantiene el orden de Wilson");
        check(profile.Blocks.Where(b=>b.Name.StartsWith("Inicio")).Count() <= 2, "La build muestra como máximo 2 opciones de objetos iniciales");
        var clone = Json.Read<BuildProfile>(Json.Write(profile));
        check(profile.Spell1Id == 4 && profile.Spell2Id == 14 && clone.Spell1Id == 4 && clone.Spell2Id == 14,
            "Lolalytics y el perfil nativo conservan los hechizos D y F en orden");
        check(profile.SpellsFor(FlashKey.D) == (4, 14) && profile.SpellsFor(FlashKey.F) == (14, 4) &&
            profile.SpellsFor(FlashKey.Profile) == (4, 14), "La preferencia D o F reordena Destello y conserva el otro hechizo");
        check(new BuildProfile { Spell1Id = 14, Spell2Id = 4 }.SpellsFor(FlashKey.D) == (4, 14) &&
            new BuildProfile { Spell1Id = 14, Spell2Id = 7 }.SpellsFor(FlashKey.F) == (14, 7) &&
            new BuildProfile().SpellsFor(FlashKey.F) == (0, 0), "La preferencia respeta builds sin Destello y builds sin hechizos");
        check(Json.Read<FavoriteSettings>("{}").FlashKey == FlashKey.Profile &&
            Json.Read<FavoriteSettings>(Json.Write(new FavoriteSettings { FlashKey = FlashKey.F })).FlashKey == FlashKey.F,
            "La tecla de Destello se guarda y las preferencias anteriores conservan el orden de la build");
        var spellVariants = fixture["summary"]!.DeepClone();
        spellVariants["win"]!["sums"] = JsonNode.Parse("""{"ids":["4","12"]}""");
        var options = LolalyticsProvider.ParseBuildOptions(spellVariants, 103, Role.Middle, "16.22", fixture["details"]);
        check(options.Popular.Profile.SpellsFor(FlashKey.Profile) == (4, 14) &&
            options.HighestWinrate.Profile.SpellsFor(FlashKey.F) == (12, 4),
            "Cada opción de Lolalytics carga su pareja de hechizos y acepta IDs numéricos o de texto");
        var runeVariants = fixture["summary"]!.DeepClone();
        runeVariants["pick"]!["runes"]!["wr"] = 54;
        runeVariants["pick"]!["runes"]!["n"] = 12000;
        runeVariants["win"]!["runes"]!["wr"] = 60;
        runeVariants["win"]!["runes"]!["n"] = 25;
        var runeOptions = LolalyticsProvider.ParseBuildOptions(runeVariants, 103, Role.Middle, "16.22", fixture["details"]);
        check(ReferenceEquals(runeOptions.MostReliableRunes, runeOptions.Popular) &&
            runeOptions.HighestWinrate.RuneWinrate > runeOptions.Popular.RuneWinrate,
            "La página con mayor muestra supera al winrate alto de una muestra pequeña");
        runeVariants["win"]!["runes"]!["n"] = 4000;
        runeOptions = LolalyticsProvider.ParseBuildOptions(runeVariants, 103, Role.Middle, "16.22", fixture["details"]);
        check(ReferenceEquals(runeOptions.MostReliableRunes, runeOptions.HighestWinrate),
            "Un winrate alto con muestra suficiente puede tener el mayor límite inferior para runas");
        var generated = runeOptions.HighestWinrate.Profile;
        var measuredGenerated = LolalyticsProvider.ScoreGeneratedRunes(generated, runeOptions, runeOptions);
        check(measuredGenerated.RuneConfidence == runeOptions.HighestWinrate.RuneConfidence,
            "Una página generada usa la medición conjunta de una página idéntica");
        var unmatched = Json.Read<BuildProfile>(Json.Write(generated));
        unmatched.Perks[0] = -1;
        var unmeasured = LolalyticsProvider.ScoreGeneratedRunes(unmatched, runeOptions, runeOptions);
        check(unmeasured.RuneConfidence == null && ReferenceEquals(runeOptions.SelectRunes(unmeasured), runeOptions.HighestWinrate),
            "La página generada sin muestra conjunta no desplaza a una página medida");
        var stronger = measuredGenerated with { RuneConfidence = WinrateConfidence.Wilson(9000, 10000) };
        check(ReferenceEquals(runeOptions.SelectRunes(stronger), stronger),
            "La página generada queda seleccionada si tiene el mayor límite inferior comparable");
        var tiedOptions = new BuildRecommendationOptions(
            runeOptions.Popular with { RuneConfidence = measuredGenerated.RuneConfidence },
            runeOptions.HighestWinrate);
        check(ReferenceEquals(tiedOptions.SelectRunes(measuredGenerated), measuredGenerated) &&
            ReferenceEquals(runeOptions.SelectRunes(measuredGenerated), runeOptions.HighestWinrate),
            "El empate entre las tres páginas favorece a la generada y un empate parcial conserva la opción medida");
        runeVariants["win"]!["runes"]!["wr"] = "NaN";
        runeOptions = LolalyticsProvider.ParseBuildOptions(runeVariants, 103, Role.Middle, "16.22", fixture["details"]);
        check(ReferenceEquals(runeOptions.MostReliableRunes, runeOptions.Popular) && runeOptions.HighestWinrate.RuneConfidence == null,
            "Las runas sin estadística válida no compiten aunque existan estadísticas de objetos");

        spellVariants["win"]!["sums"] = JsonNode.Parse("""{"ids":[4,32]}""");
        check(LolalyticsProvider.ParseSummary(spellVariants, 103, Role.Middle, "16.22", variant: "win").Spell2Id == 14 &&
            LolalyticsProvider.ParseSummary(spellVariants, 103, Role.Middle, "16.22", isAram: true, variant: "win").Spell2Id == 32,
            "Una pareja incompatible recurre a la otra variante y Marca se importa en ARAM");
        spellVariants["pick"]!["sums"] = null;
        check(LolalyticsProvider.ParseSummary(spellVariants, 103, Role.Middle, "16.22").SpellsFor(FlashKey.Profile) == (0, 0),
            "Una build sin una pareja válida deja los hechizos sin configurar");
        var legacy = Json.Read<BuildProfile>("{}");
        data.ValidateSummonerSpells(legacy);
        check(legacy.Spell1Id == 0 && legacy.Spell2Id == 0, "Perfiles anteriores conservan los hechizos actuales de League");
        clone.Spell2Id = clone.Spell1Id;
        try { data.ValidateSummonerSpells(clone); check(false, "Rechaza dos hechizos iguales"); }
        catch (InvalidDataException) { check(true, "Rechaza dos hechizos iguales"); }
        clone.Spell2Id = 32;
        try { data.ValidateSummonerSpells(clone); check(false, "Marca es exclusiva de ARAM"); }
        catch (InvalidDataException) { check(true, "Marca es exclusiva de ARAM"); }
        clone.IsAram = true;
        data.ValidateSummonerSpells(clone);
        check(clone.EarlySkills.SequenceEqual(profile.EarlySkills) && clone.ItemEvidence.SequenceEqual(profile.ItemEvidence), "Perfil nativo conserva habilidades y evidencia al guardar y recargar");
        using var champions = new Dataset("""{"version":"test","date":"test","championData":{"103":{"id":"Ahri","name":"Ahri","statsByRole":{"2":{"games":1000,"wins":600}}}}}""");
        var controller = new AutoDraftController(); AutomaticPickRequest? request=null;
        var draft = new DraftSession { GameId=42,LocalPlayerCellId=1,MyTeam=[new(){CellId=1,AssignedPosition="middle"}],Actions=[[new(){Id=9,ActorCellId=1,Type="pick",IsInProgress=true}]] };
        await controller.TickAsync(champions,null,draft,[103],new FavoriteSettings(),Role.Middle,DateTimeOffset.UtcNow,r=>{request=r;return Task.FromResult(true);});
        check(request is {ChampionId:103,Complete:false}, "Sin favoritos se preselecciona la mejor opción del rol sin confirmar a ciegas");
        var handler = new FakeLeague {Completed=true,TimerPhase="BAN_PICK",InProgress=false,ChampionId=103};
        using var lcu = new LcuClient(new HttpClient(handler){BaseAddress=new Uri("https://127.0.0.1:29999/")}, leagueRoot);
        var target = new FinalLoadoutTarget(700,103,Role.Middle,RequireFinalization:false);
        await lcu.ImportSummonerSpellsAsync(profile, data, target: target);
        var spellWrite = handler.Writes.Single();
        check(spellWrite.Method == "PATCH" && spellWrite.Path.EndsWith("/session/my-selection") &&
            spellWrite.Body["spell1Id"]!.GetValue<int>() == 4 && spellWrite.Body["spell2Id"]!.GetValue<int>() == 14 &&
            spellWrite.Body.AsObject().Count == 2, "LCU aplica D y F sin cambiar la skin");
        await lcu.ImportRunesAsync(profile,data,target:target); await lcu.ImportItemsAsync(profile,data,target:target);
        var imported = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(leagueRoot, "Config", "Champions", "Ahri", "Recommended", "draftoptimizer-103-Middle.json")))!;
        check(imported["title"]!.GetValue<string>() == "DF: Ahri - Middle" && imported["blocks"]!.AsArray().All(b => !b!["type"]!.GetValue<string>().Contains(" · confianza ")), "Título enviado identifica DF, campeón y línea, sin sufijos en bloques");
        check(handler.Writes.Count==2,"Cliente permite hechizos, runas y objetos de la misma partida justo después del lock-in");
        await lcu.ImportSummonerSpellsAsync(profile, data, target: target, flashKey: FlashKey.F);
        var flashWrite = handler.Writes.Last().Body;
        check(flashWrite["spell1Id"]!.GetValue<int>() == 14 && flashWrite["spell2Id"]!.GetValue<int>() == 4 && profile.Spell1Id == 4,
            "El cliente recibe Destello en F y el perfil conserva su orden guardado");
        handler.Completed=false; int writes=handler.Writes.Count;
        try {await lcu.ImportRunesAsync(profile,data,target:target);} catch(InvalidOperationException){}
        try { await lcu.ImportSummonerSpellsAsync(profile, data, target: target); } catch (InvalidOperationException) { }
        check(handler.Writes.Count==writes,"Una preselección no confirmada no dispara importación temprana");
        handler.Completed = true;
        handler.GameId++;
        try { await lcu.ImportSummonerSpellsAsync(profile, data, target: target); } catch (InvalidOperationException) { }
        check(handler.Writes.Count == writes, "El cambio de partida impide aplicar hechizos automáticamente");
        handler.GameId = target.GameId;
        handler.SummonerId = 8;
        handler.RunePages = """[{"id":99,"name":"Personal","isEditable":true},{"id":43,"name":"DraftOptimizer ARAM","isEditable":true}]""";
        await lcu.ImportRunesAsync(profile,data,target:target);
        check(handler.Writes.Last().Method == "PUT" && handler.Writes.Last().Path.EndsWith("/pages/43"),
            "Al cambiar de cuenta reutiliza la página propia del otro modo sin crear una página adicional");
        handler.RunePages = """
            [{"id":98,"name":"Reciente","isEditable":true,"lastModified":200},
             {"id":99,"name":"Antigua","isEditable":true,"lastModified":100},
             {"id":1,"name":"Predefinida","isEditable":false,"lastModified":50}]
            """;
        var beforeFull = handler.Writes.Count;
        await lcu.ImportRunesAsync(profile, data, target: target);
        check(handler.Writes.Skip(beforeFull).Select(w => w.Method).SequenceEqual(["POST"]),
            "Crea una página si queda espacio");
        handler.RuneCreationError = "Maximum pages reached";
        beforeFull = handler.Writes.Count;
        await lcu.ImportRunesAsync(profile, data, target: target);
        check(handler.Writes.Skip(beforeFull).Select(w => w.Method).SequenceEqual(["POST", "PUT"]) &&
            handler.Writes.Last().Path.EndsWith("/pages/99"), "Al alcanzar el límite reemplaza la página editable menos reciente");
        handler.RuneCreationError = "Invalid perk selection";
        beforeFull = handler.Writes.Count;
        bool rejectedRunes = false;
        try { await lcu.ImportRunesAsync(profile, data, target: target); }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.BadRequest) { rejectedRunes = true; }
        check(rejectedRunes && handler.Writes.Skip(beforeFull).Select(w => w.Method).SequenceEqual(["POST"]),
            "Una selección de runas rechazada no reemplaza ninguna página");
        handler.OnPages = () => handler.SummonerId++;
        beforeFull = handler.Writes.Count;
        try { await lcu.ImportRunesAsync(profile,data,target:target); check(false,"Detecta cambio durante lectura de runas"); }
        catch (InvalidOperationException) { check(handler.Writes.Count == beforeFull,"Cambiar de cuenta durante la lectura cancela el envío de runas"); }
    }
}
