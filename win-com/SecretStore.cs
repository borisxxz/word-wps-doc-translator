using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DocTranslatorAddIn
{
    public enum SecretLoadStatus
    {
        Ok = 0,
        Missing = 1,
        RecoveredFromBackup = 2,
        CorruptOrUnreadable = 3
    }

    public static class SecretStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("WordDocTranslator.DPAPI.v1");
        private static readonly object IoLock = new object();
        private const string MutexName = @"Local\WordDocTranslator.SecretStore.v1";

        [ThreadStatic]
        private static JavaScriptSerializer _tlsJson;
        private static JavaScriptSerializer Json
        {
            get { return _tlsJson ?? (_tlsJson = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }); }
        }

        private static string StorePath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "WordDocTranslator");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "config.dpapi");
            }
        }

        private static T WithCrossProcessLock<T>(Func<T> action)
        {
            lock (IoLock)
            {
                bool acquired = false;
                using (var mtx = new Mutex(false, MutexName))
                {
                    try
                    {
                        try { acquired = mtx.WaitOne(5000); }
                        catch (AbandonedMutexException) { acquired = true; }
                        return action();
                    }
                    finally
                    {
                        if (acquired)
                        {
                            try { mtx.ReleaseMutex(); } catch { }
                        }
                    }
                }
            }
        }

        public static void Save(object data)
        {
            string plain = Json.Serialize(data);
            byte[] plainBytes = Encoding.UTF8.GetBytes(plain);
            byte[] cipher;
            try
            {
                cipher = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            }
            finally
            {
                Array.Clear(plainBytes, 0, plainBytes.Length);
            }

            WithCrossProcessLock<bool>(() =>
            {
                string target = StorePath;
                string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                string bak = target + ".bak";
                try
                {
                    File.WriteAllBytes(tmp, cipher);
                    if (File.Exists(target))
                    {
                        try { File.Replace(tmp, target, bak, true); }
                        catch
                        {
                            File.Copy(tmp, target, true);
                            try { File.Delete(tmp); } catch { }
                        }
                    }
                    else
                    {
                        File.Move(tmp, target);
                    }
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                return true;
            });
        }

        private static object TryReadFile(string path)
        {
            byte[] cipher = File.ReadAllBytes(path);
            if (cipher.Length == 0) throw new InvalidDataException("Empty secret store file");
            byte[] plainBytes = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                string plain = Encoding.UTF8.GetString(plainBytes);
                return Json.DeserializeObject(plain);
            }
            finally
            {
                Array.Clear(plainBytes, 0, plainBytes.Length);
            }
        }

        public static object TryLoad(out SecretLoadStatus status)
        {
            SecretLoadStatus localStatus = SecretLoadStatus.Missing;
            object result = WithCrossProcessLock<object>(() =>
            {
                string target = StorePath;
                string bak = target + ".bak";
                if (!File.Exists(target))
                {
                    if (File.Exists(bak))
                    {
                        try
                        {
                            var fromBak = TryReadFile(bak);
                            localStatus = SecretLoadStatus.RecoveredFromBackup;
                            DiagLog.Warn("SecretStore", "Primary config missing; recovered from .bak");
                            return fromBak;
                        }
                        catch (Exception exBak)
                        {
                            DiagLog.Error("SecretStore", "Backup config unreadable", exBak);
                            localStatus = SecretLoadStatus.CorruptOrUnreadable;
                            return null;
                        }
                    }
                    localStatus = SecretLoadStatus.Missing;
                    return null;
                }

                try
                {
                    var obj = TryReadFile(target);
                    localStatus = SecretLoadStatus.Ok;
                    return obj;
                }
                catch (Exception ex)
                {
                    DiagLog.Error("SecretStore", "Primary config.dpapi failed to decrypt/parse", ex);
                    // Preserve corrupt file for user recovery
                    try
                    {
                        string corruptBak = target + ".corrupt." + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                        if (!File.Exists(corruptBak)) File.Copy(target, corruptBak, false);
                    }
                    catch { }

                    // Attempt recovery from .bak before giving up
                    if (File.Exists(bak))
                    {
                        try
                        {
                            var fromBak = TryReadFile(bak);
                            localStatus = SecretLoadStatus.RecoveredFromBackup;
                            DiagLog.Warn("SecretStore", "Recovered configuration from config.dpapi.bak");
                            return fromBak;
                        }
                        catch (Exception exBak)
                        {
                            DiagLog.Error("SecretStore", "Backup config.dpapi.bak also unreadable", exBak);
                        }
                    }
                    localStatus = SecretLoadStatus.CorruptOrUnreadable;
                    return null;
                }
            });
            status = localStatus;
            return result;
        }

        public static object Load()
        {
            SecretLoadStatus st;
            return TryLoad(out st);
        }
    }
}
