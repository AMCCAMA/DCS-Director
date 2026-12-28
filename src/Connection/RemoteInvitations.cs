using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Director;

// Keep the existing pin + 24-byte secret wire format. Only explicitly issued
// long-term invitations survive a restart, scoped to the current DCS profile.
internal sealed class RemoteInvitations : IDisposable
{
    readonly object gate = new();
    readonly List<byte[]> singles = [];
    readonly string file;
    readonly byte[] scope;
    readonly byte[] pin;
    byte[]? reusable;
    bool closed;
    internal bool Unreadable { get; private set; }
    internal X509Certificate2 Certificate { get; }
    internal int Pending { get { lock(gate) return singles.Count; } }
    internal bool HasLong { get { lock(gate) return reusable!=null; } }

    internal RemoteInvitations(string root,string profile)
    {
        var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)).ToUpperInvariant();
        scope=SHA256.HashData(Encoding.UTF8.GetBytes(path));
        file=Path.Combine(root,"Invites",Convert.ToHexString(scope)+".bin");
        if(File.Exists(file))
        {
            try
            {
                var data=ProtectedData.Unprotect(File.ReadAllBytes(file),scope,DataProtectionScope.CurrentUser);
                try
                {
                    if(data.Length<=24) throw new CryptographicException();
                    var cert=RemoteProtocol.LoadCertificate(data.AsSpan(24));
                    if(!cert.HasPrivateKey || cert.NotAfter.ToUniversalTime()<=DateTime.UtcNow)
                    {
                        cert.Dispose();
                        throw new CryptographicException();
                    }
                    Certificate=cert;
                    reusable=data[..24];
                }
                finally { CryptographicOperations.ZeroMemory(data); }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                // Never overwrite an unreadable credential without explicit revocation.
                Unreadable=true;
            }
        }
        Certificate ??= RemoteProtocol.CreateCertificate();
        pin=Certificate.GetCertHash(HashAlgorithmName.SHA256);
    }

    string Encode(byte[] secret) => Convert.ToBase64String([..pin,..secret]);

    internal string LongCode()
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(closed,this);
            if(Unreadable) throw new IOException(Ui.T("长期码无法读取，请先撤销再重新生成。"));
            if(reusable!=null) return Encode(reusable);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            var pfx=Certificate.Export(X509ContentType.Pfx);
            var data=new byte[24+pfx.Length];
            try
            {
                RandomNumberGenerator.Fill(data.AsSpan(0,24));
                pfx.CopyTo(data,24);
                File.WriteAllBytes(temp,ProtectedData.Protect(data,scope,DataProtectionScope.CurrentUser));
                File.Move(temp,file);
                reusable=data[..24];
                return Encode(reusable);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
                CryptographicOperations.ZeroMemory(data);
                File.Delete(temp);
            }
        }
    }

    internal void RevokeLong()
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(closed,this);
            if(reusable==null && !Unreadable) return;
            File.Delete(file);
            if(reusable!=null) CryptographicOperations.ZeroMemory(reusable);
            reusable=null;
            Unreadable=false;
        }
    }

    internal string SingleCode(Action<string>? copy=null)
    {
        byte[] token;
        string code;
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(closed,this);
            if(singles.Count>=RemoteHost.Capacity)
                throw new IOException(Ui.T("待使用的单次码已满，请等待使用或清空单次码。"));
            token=RandomNumberGenerator.GetBytes(24);
            singles.Add(token);
            code=Encode(token);
        }
        try
        {
            copy?.Invoke(code);
            return code;
        }
        catch
        {
            lock(gate)
            {
                singles.Remove(token);
                CryptographicOperations.ZeroMemory(token);
            }
            throw;
        }
    }

    internal void ClearSingles()
    {
        lock(gate)
        {
            foreach(var token in singles) CryptographicOperations.ZeroMemory(token);
            singles.Clear();
        }
    }

    // Called only after TLS, protocol and nickname validation. Consume under
    // the same lock as issuance and revocation, even for concurrent joins.
    internal bool Admit(string credential)
    {
        Span<byte> input=stackalloc byte[24];
        if(!Convert.TryFromBase64String(credential,input,out int count) || count!=24) return false;
        lock(gate)
        {
            if(closed) return false;
            if(reusable!=null && CryptographicOperations.FixedTimeEquals(input,reusable)) return true;
            for(int i=0;i<singles.Count;i++)
            {
                if(!CryptographicOperations.FixedTimeEquals(input,singles[i])) continue;
                CryptographicOperations.ZeroMemory(singles[i]);
                singles.RemoveAt(i);
                return true;
            }
            return false;
        }
    }

    public void Dispose()
    {
        lock(gate)
        {
            closed=true;
            ClearSingles();
            if(reusable!=null) CryptographicOperations.ZeroMemory(reusable);
            reusable=null;
            Certificate.Dispose();
        }
    }
}
