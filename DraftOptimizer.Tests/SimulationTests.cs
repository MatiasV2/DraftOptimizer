using DraftOptimizer.Core;

static class SimulationTests
{
    public static void Run(Action<bool, string> check)
    {
        var simulation = new DraftSimulation();
        int[] order = [0, 1, 1, 0, 0, 1, 1, 0, 0, 1];
        check(simulation.NextSide == 0 && simulation.Picks.Count == 0, "Simulación inicia vacía por el lado azul");
        foreach (var (side, index) in order.Select((side, index) => (side, index)))
        {
            check(simulation.NextSide == side, $"Orden de selección correcto en turno {index + 1}");
            var role = Enum.GetValues<Role>().First(simulation.CanUseRole);
            simulation.Pick(index + 1, role);
        }
        check(simulation.Complete && simulation.NextSide == -1 && !simulation.CanUseRole(Role.Middle), "Simulación cierra después de diez picks");
        var blue = simulation.Session(0); var red = simulation.Session(1);
        check(blue.MyTeam.Count == 5 && blue.TheirTeam.Count == 5 && blue.HasCompositionPicks, "Simulación genera composición completa para el analizador existente");
        check(blue.MyTeam.Select(p => p.ChampionId).SequenceEqual(red.TheirTeam.Select(p => p.ChampionId)), "Perspectiva roja invierte correctamente los equipos");
        bool blocked = false; try { simulation.Pick(20, Role.Top); } catch (InvalidOperationException) { blocked = true; }
        check(blocked, "No se aceptan picks después del cierre");
        simulation.Undo(); check(!simulation.Complete && simulation.NextSide == 1, "Deshacer restaura turno y equipo");
        blocked = false; try { simulation.Pick(1, Role.Support); } catch (InvalidOperationException) { blocked = true; }
        check(blocked && simulation.Picks.Count == 9, "No se permiten campeones duplicados entre equipos");
        simulation.Reset(); simulation.Pick(103, Role.Middle); simulation.Pick(238, Role.Middle);
        check(!simulation.CanUseRole(Role.Middle), "Una posición ocupada no puede repetirse dentro del equipo");
        simulation.Reset(); check(simulation.Picks.Count == 0 && simulation.NextSide == 0, "Reiniciar elimina todas las selecciones");

        var live = new DraftSession
        {
            GameId = 123, LocalPlayerCellId = 2,
            MyTeam =
            [
                new Player { CellId = 0, ChampionId = 103, AssignedPosition = "middle" },
                new Player { CellId = 1, ChampionId = 64, AssignedPosition = "jungle" },
                new Player { CellId = 2, ChampionPickIntent = 22 },
                new Player { CellId = 3, ChampionId = 51 }
            ],
            TheirTeam = [new Player { CellId = 5 }, new Player { CellId = 6, ChampionId = 238 }],
            Actions =
            [
                [new DraftAction { Id = 0, ActorCellId = 0, Type = "ban", Completed = true, ChampionId = 157 }],
                [new DraftAction { Id = 3, ActorCellId = 1, Type = "pick", Completed = true, ChampionId = 64 }],
                [new DraftAction { Id = 4, ActorCellId = 5, Type = "pick", Completed = true, ChampionId = 266 }],
                [
                    new DraftAction { Id = 5, ActorCellId = 0, Type = "pick", Completed = true, ChampionId = 103 },
                    new DraftAction { Id = 6, ActorCellId = 3, Type = "pick", ChampionId = 51 }
                ]
            ]
        };
        var snapshot = DraftSimulation.FromClient(live);
        check(snapshot.MyTeam.Select(p => p.ChampionId).SequenceEqual([64, 103]), "Sincronización ordena los picks aliados y omite las preselecciones");
        check(snapshot.TheirTeam.Select(p => p.ChampionId).SequenceEqual([266, 238]), "Sincronización combina acciones y campeones visibles del rival");
        check(snapshot.MyTeam[0].AssignedPosition == "jungle" && snapshot.LocalPlayerCellId == -1, "La comparación conserva las líneas asignadas y evalúa cualquier posición");
        check(snapshot.Unavailable().SetEquals([64, 103, 266, 238, 157]), "Los candidatos excluyen picks confirmados y baneos");

        live.Timer = new DraftTimer { Phase = "FINALIZATION" };
        live.MyTeam[0].ChampionId = 64;
        live.MyTeam[1].ChampionId = 103;
        snapshot = DraftSimulation.FromClient(live);
        check(snapshot.MyTeam[0].ChampionId == 103 && snapshot.MyTeam[0].AssignedPosition == "jungle", "La composición final refleja los intercambios de campeón");
    }
}
