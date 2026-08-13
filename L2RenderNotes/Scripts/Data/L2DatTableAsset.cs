using System;
using UnityEngine;

namespace L2.Client.Data
{
    /// <summary>
    /// Build-time DAT table asset produced by L2.Convert.Dat.
    /// <see cref="rowsJson"/> is a JSON document: { table, version, rowCount, rows:[{...}] }.
    /// </summary>
    [CreateAssetMenu(menuName = "L2/DAT Table", fileName = "DatTable")]
    public sealed class L2DatTableAsset : ScriptableObject
    {
        public string tableName = "";
        public string version = "";
        public int rowCount;
        [TextArea(8, 32)]
        public string rowsJson = "";
    }
}
