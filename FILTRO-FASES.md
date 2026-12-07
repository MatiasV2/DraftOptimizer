# Filtro experimental de fases

En Campeones, usa «Importar fases» y selecciona un JSON con el formato de [datos-fases-ejemplo.json](datos-fases-ejemplo.json). Los valores del ejemplo son ficticios y sirven solo para probar; cambia `patch` para que coincida con el parche del catálogo. La importación dura hasta cerrar la aplicación.

Cada muestra contiene victorias y partidas terminadas en los intervalos [0,15), [15,30) y [30,infinito), en minutos. Los roles son Top = 0, Jungle = 1, Middle = 2, Bottom = 3 y Support = 4. La fuente, rango, región y parche deben describir los datos. El archivo no descarga datos automáticamente. No mezcles muestras de distintos rangos, regiones o parches.

Se exigen 100 partidas en cada fase; de otro modo el campeón figura como sin datos suficientes. Una diferencia inferior a 2 puntos porcentuales entre la fase más alta y la más baja se considera estable. En otro caso, se marcan las fases a un punto porcentual o menos del máximo. Estas constantes son experimentales, sin ajuste por incertidumbre. La clasificación interna de fuerza usa el winrate ponderado total: débil bajo 48 %, fuerte sobre 52 % y equilibrado entre ambos; es una referencia provisional fija, no una comparación con el promedio de la posición.

El filtro afecta solo la vista de la lista principal; el cálculo de recomendaciones y la selección automática utilizan todos sus candidatos. Los datos de Grieta no se aplican a ARAM. Un parche distinto se considera sin datos. El winrate por duración no mide directamente la fuerza durante cada fase.
