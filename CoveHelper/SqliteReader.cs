using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace CoveHelper
{
    /// <summary>Read-only access to an SQLite file through the server's own SQLitePCL.pretty (reflection: Emby ships a
    /// fork whose API differs from the NuGet package; only Open, PrepareStatement(string), MoveNext/Current and
    /// IsDBNull/GetString are used).</summary>
    internal sealed class SqliteReader : IDisposable
    {
        private readonly object _conn;
        private static Assembly _asm;

        private SqliteReader(object conn) { _conn = conn; }

        private static Assembly Asm()
        {
            if (_asm != null) return _asm;
            _asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SQLitePCL.pretty");
            if (_asm == null) _asm = Assembly.Load(new AssemblyName("SQLitePCL.pretty"));
            return _asm;
        }

        public static SqliteReader Open(string path)
        {
            var asm = Asm();
            var sqlite3 = asm.GetType("SQLitePCL.pretty.SQLite3", true);
            var flagsT = asm.GetType("SQLitePCL.pretty.ConnectionFlags", true);
            var open = sqlite3.GetMethods(BindingFlags.Public | BindingFlags.Static).First(m =>
            {
                var p = m.GetParameters();
                return m.Name == "Open" && p.Length == 4 && p[0].ParameterType == typeof(string) && p[1].ParameterType == flagsT && p[3].ParameterType == typeof(bool);
            });
            var flags = Enum.ToObject(flagsT, 0x1 | 0x8000 | 0x40000);   // ReadOnly | NoMutex | PrivateCache
            return new SqliteReader(open.Invoke(null, new object[] { path, flags, null, true }));
        }

        /// <summary>Rows as object[] of strings (null for NULL).</summary>
        public IEnumerable<object[]> Query(string sql, int columns)
        {
            var asm = Asm();
            var ext = asm.GetType("SQLitePCL.pretty.DatabaseConnection", true);
            var idb = asm.GetType("SQLitePCL.pretty.IDatabaseConnection", true);
            var prep = ext.GetMethods(BindingFlags.Public | BindingFlags.Static).First(m =>
            {
                var p = m.GetParameters();
                return m.Name == "PrepareStatement" && p.Length == 2 && p[0].ParameterType == idb && p[1].ParameterType == typeof(string);
            });
            object stmt;
            try { stmt = prep.Invoke(null, new[] { _conn, sql }); }
            catch (TargetInvocationException e) { throw e.InnerException ?? e; }
            using ((IDisposable)stmt)
            {
                var en = (IEnumerator)stmt;
                MethodInfo isNull = null, getString = null;
                while (true)
                {
                    bool more;
                    try { more = en.MoveNext(); } catch (TargetInvocationException e) { throw e.InnerException ?? e; }
                    if (!more) yield break;
                    var row = en.Current;
                    if (getString == null)
                    {
                        var rs = asm.GetType("SQLitePCL.pretty.IResultSet", true);
                        isNull = rs.GetMethod("IsDBNull", new[] { typeof(int) });
                        getString = rs.GetMethod("GetString", new[] { typeof(int) });
                    }
                    var o = new object[columns];
                    for (int i = 0; i < columns; i++)
                        o[i] = (bool)isNull.Invoke(row, new object[] { i }) ? null : (string)getString.Invoke(row, new object[] { i });
                    yield return o;
                }
            }
        }

        public void Dispose() { try { (_conn as IDisposable)?.Dispose(); } catch { } }
    }

}
