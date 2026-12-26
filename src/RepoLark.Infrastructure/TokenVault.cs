using System.Runtime.InteropServices;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Tokens in the credential vault that the system has for its user, called directly: a program run for it would get the
// token on its command line or through a pipe. Without a vault it says so. It never falls back to a file.
public abstract class TokenVault : ITokenVault
{
    private const string App = "RepoLark";

    public abstract string Name { get; }

    public static ITokenVault System() => OperatingSystem.IsWindows() ? new WindowsVault()
        : OperatingSystem.IsMacOS() ? new MacVault() : new SecretServiceVault();

    public Task<HostToken?> ReadAsync(HostAccount account) => RunAsync(() => HostToken.Parse(Read(Key(account))));
    public Task DeleteAsync(HostAccount account) => RunAsync(() => { Delete(Key(account)); return true; });

    public Task SaveAsync(HostAccount account, HostToken token) => RunAsync(() =>
    {
        Save(Key(account), token.Reveal());
        if (Read(Key(account)) != token.Reveal()) throw Failure();
        return true;
    });

    protected abstract string? Read(string key);
    protected abstract void Save(string key, string token);
    protected abstract void Delete(string key);

    private static string Key(HostAccount account) => $"{account.Host}/{account.Login}";
    protected VaultException Failure() => new($"{Name} is not available or did not allow it.");

    // The vault can ask the user something first, so it must not be waited for on the UI thread.
    private Task<T> RunAsync<T>(Func<T> work) => Task.Run(() =>
    {
        try
        {
            return work();
        }
        // The library is not installed, or is another version.
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw Failure();
        }
    });

    private sealed class WindowsVault : TokenVault
    {
        private const uint Generic = 1, ThisComputer = 2;
        private const int NotFound = 1168;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            public uint Flags, Type;
            public string Target;
            public string? Comment;
            public uint WrittenLow, WrittenHigh, Size;
            public IntPtr Blob;
            public uint Persist, AttributeCount;
            public IntPtr Attributes;
            public string? Alias, User;
        }

        [DllImport("advapi32", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);
        [DllImport("advapi32", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(ref Credential credential, uint flags);
        [DllImport("advapi32", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string target, uint type, uint flags);
        [DllImport("advapi32")]
        private static extern void CredFree(IntPtr credential);

        public override string Name => "Windows Credential Manager";

        private static string Target(string key) => $"{App}:{key}";

        protected override string? Read(string key)
        {
            if (!CredRead(Target(key), Generic, 0, out var found))
                return Marshal.GetLastPInvokeError() == NotFound ? null : throw Failure();
            try
            {
                var credential = Marshal.PtrToStructure<Credential>(found);
                return Marshal.PtrToStringUTF8(credential.Blob, (int)credential.Size);
            }
            finally
            {
                CredFree(found);
            }
        }

        protected override void Save(string key, string token)
        {
            var blob = Marshal.StringToCoTaskMemUTF8(token);
            try
            {
                var credential = new Credential
                {
                    Type = Generic, Target = Target(key), User = key, Blob = blob, Size = (uint)Encoding.UTF8.GetByteCount(token), Persist = ThisComputer
                };
                if (!CredWrite(ref credential, 0)) throw Failure();
            }
            finally
            {
                Marshal.ZeroFreeCoTaskMemUTF8(blob);
            }
        }

        protected override void Delete(string key)
        {
            if (!CredDelete(Target(key), Generic, 0) && Marshal.GetLastPInvokeError() != NotFound) throw Failure();
        }
    }

    // The calls for the login keychain. Apple advises newer ones, which need an app that is signed with a team's identity
    // to work without asking the user each time.
    private sealed class MacVault : TokenVault
    {
        private const string Security = "/System/Library/Frameworks/Security.framework/Security";
        private const int Found = 0, NotFound = -25300;

        [DllImport(Security)]
        private static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
            uint accountLength, byte[] account, uint length, byte[] password, IntPtr item);
        [DllImport(Security)]
        private static extern int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
            uint accountLength, byte[] account, out uint length, out IntPtr password, out IntPtr item);
        [DllImport(Security)]
        private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr password);
        [DllImport(Security)]
        private static extern int SecKeychainItemDelete(IntPtr item);
        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        private static extern void CFRelease(IntPtr item);

        private static readonly byte[] Service = Encoding.UTF8.GetBytes(App);

        public override string Name => "Keychain";

        private string? Find(string key, bool delete)
        {
            var account = Encoding.UTF8.GetBytes(key);
            var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account,
                out var length, out var password, out var item);
            if (status == NotFound) return null;
            if (status != Found) throw Failure();
            try
            {
                if (delete && SecKeychainItemDelete(item) != 0) throw Failure();
                return Marshal.PtrToStringUTF8(password, (int)length);
            }
            finally
            {
                _ = SecKeychainItemFreeContent(IntPtr.Zero, password);
                CFRelease(item);
            }
        }

        protected override string? Read(string key) => Find(key, delete: false);
        protected override void Delete(string key) => Find(key, delete: true);

        protected override void Save(string key, string token)
        {
            Delete(key);
            var (account, password) = (Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(token));
            if (SecKeychainAddGenericPassword(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account,
                    (uint)password.Length, password, IntPtr.Zero) != 0) throw Failure();
        }
    }

    // GNOME Keyring, KWallet and others behind the Secret Service, through libsecret.
    private sealed class SecretServiceVault : TokenVault
    {
        private const string Secret = "libsecret-1.so.0", GLib = "libglib-2.0.so.0";

        [DllImport(Secret)]
        private static extern int secret_password_storev_sync(IntPtr schema, IntPtr attributes, IntPtr collection,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string label, IntPtr password, IntPtr cancellable, out IntPtr error);
        [DllImport(Secret)]
        private static extern IntPtr secret_password_lookupv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);
        [DllImport(Secret)]
        private static extern int secret_password_clearv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);
        [DllImport(Secret)]
        private static extern void secret_password_free(IntPtr password);
        [DllImport(GLib)]
        private static extern IntPtr g_hash_table_new(IntPtr hash, IntPtr equal);
        [DllImport(GLib)]
        private static extern int g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);
        [DllImport(GLib)]
        private static extern void g_hash_table_unref(IntPtr table);
        [DllImport(GLib)]
        private static extern void g_error_free(IntPtr error);

        public override string Name => "The system's keyring";

        private delegate T Call<T>(IntPtr attributes, out IntPtr error);

        // What an entry is found by. Without a schema, the library takes these as they are.
        private T With<T>(string key, Call<T> call)
        {
            var glib = NativeLibrary.Load(GLib);
            var strings = new[] { "application", App, "account", key }.Select(Marshal.StringToCoTaskMemUTF8).ToArray();
            var table = g_hash_table_new(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
            try
            {
                for (var i = 0; i < strings.Length; i += 2) g_hash_table_insert(table, strings[i], strings[i + 1]);
                var result = call(table, out var error);
                if (error == IntPtr.Zero) return result;
                g_error_free(error);
                throw Failure();
            }
            finally
            {
                g_hash_table_unref(table);
                foreach (var text in strings) Marshal.FreeCoTaskMem(text);
            }
        }

        protected override string? Read(string key)
        {
            var found = With(key, (IntPtr attributes, out IntPtr error) => secret_password_lookupv_sync(IntPtr.Zero, attributes, IntPtr.Zero, out error));
            if (found == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(found);
            }
            finally
            {
                secret_password_free(found);
            }
        }

        protected override void Save(string key, string token)
        {
            var password = Marshal.StringToCoTaskMemUTF8(token);
            try
            {
                if (With(key, (IntPtr attributes, out IntPtr error) => secret_password_storev_sync(IntPtr.Zero, attributes, IntPtr.Zero,
                        $"{App}: {key}", password, IntPtr.Zero, out error)) == 0) throw Failure();
            }
            finally
            {
                Marshal.ZeroFreeCoTaskMemUTF8(password);
            }
        }

        protected override void Delete(string key) =>
            With(key, (IntPtr attributes, out IntPtr error) => secret_password_clearv_sync(IntPtr.Zero, attributes, IntPtr.Zero, out error));
    }
}
