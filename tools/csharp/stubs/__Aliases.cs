// Компилятор из песочницы подмешивает «неявные using» (System, System.Collections.Generic, System.IO, System.Linq,
// System.Net.Http, System.Threading, System.Threading.Tasks) во все файлы. Файл Unity с одним `using UnityEngine;`
// от этого получает «'Object' is ambiguous between UnityEngine.Object and object». Псевдонимы побеждают
// using-пространства имён, поэтому две настоящие коллизии имён снимаем здесь. Реальные коллизии (файл сам
// подключает и System, и UnityEngine) ловит check.mjs отдельно.
global using Object = UnityEngine.Object;
global using Random = UnityEngine.Random;
