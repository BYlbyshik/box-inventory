using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Math;

namespace BoxInventory.Windows;

internal interface IMeshJournal
{
    IReadOnlyCollection<string> Ids();
    byte[] ReadRecord(string id);
    void AcceptRecord(string id, byte[] payload);
}

internal static class MeshProtocol
{
    internal const int DiscoveryPort = 48436;
    internal const string Version = "boxinventory-mesh/1";
    private const int HandshakeLimit = 12 * 1024;
    private const int MaxIds = 250_000;
    private const int IdListLimit = MaxIds * 37;
    private const int RecordLimit = 7 * 1024 * 1024;
    private const int Tag = 16, IdLength = 36;
    private static readonly byte[] Received = [1];
    private static readonly Regex Id = new("^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$", RegexOptions.CultureInvariant);
    private static readonly Regex Number = new("^-?[0-9a-f]{1,768}$", RegexOptions.CultureInvariant);

    internal static string Phrase(string value)
    {
        string normalized = value.Normalize(NormalizationForm.FormC);
        if (normalized.Length is 0 or > 256)
            throw new ArgumentException("Введите фразу длиной от 1 до 256 символов.");
        return normalized;
    }

    internal static bool IsId(string id) => id.Length == IdLength && Id.IsMatch(id);

    internal static void Exchange(Stream stream, string phrase, bool initiator, IMeshJournal journal)
    {
        using Session session = Authenticate(stream, phrase, initiator);
        var local = new SortedSet<string>(journal.Ids(), StringComparer.Ordinal);
        if (local.Count > MaxIds) throw new InvalidDataException("Слишком много изменений.");
        SortedSet<string> remote;
        if (initiator)
        {
            session.Write(Bytes(string.Join('\n', local)));
            remote = ReadIds(session);
        }
        else
        {
            remote = ReadIds(session);
            session.Write(Bytes(string.Join('\n', local)));
        }
        string[] send = local.Except(remote, StringComparer.Ordinal).ToArray();
        string[] receive = remote.Except(local, StringComparer.Ordinal).ToArray();
        if (initiator)
        {
            Transmit(session, journal, send);
            Ingest(session, journal, receive);
        }
        else
        {
            Ingest(session, journal, receive);
            Transmit(session, journal, send);
        }
        session.Write(Received);
        if (!session.Read(1).AsSpan().SequenceEqual(Received))
            throw new InvalidDataException("Обмен не завершён.");
    }

    private static SortedSet<string> ReadIds(Session session)
    {
        string text = Encoding.ASCII.GetString(session.Read(IdListLimit));
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        if (text.Length != 0)
        {
            foreach (string id in text.Split('\n'))
                if (!IsId(id) || !ids.Add(id) || ids.Count > MaxIds)
                    throw new InvalidDataException("Неверный список изменений.");
        }
        return ids;
    }

    private static void Transmit(Session session, IMeshJournal journal, string[] ids)
    {
        foreach (string id in ids)
        {
            byte[] data = journal.ReadRecord(id);
            if (data.Length > RecordLimit) throw new InvalidDataException("Слишком большой файл синхронизации.");
            var payload = new byte[IdLength + data.Length];
            Encoding.ASCII.GetBytes(id, payload.AsSpan(0, IdLength));
            data.CopyTo(payload.AsSpan(IdLength));
            session.Write(payload);
        }
    }

    private static void Ingest(Session session, IMeshJournal journal, string[] ids)
    {
        foreach (string id in ids)
        {
            byte[] payload = session.Read(IdLength + RecordLimit);
            if (payload.Length <= IdLength || Encoding.ASCII.GetString(payload, 0, IdLength) != id)
                throw new InvalidDataException("Получен неожиданный файл синхронизации.");
            journal.AcceptRecord(id, payload[IdLength..]);
        }
    }

    private static Session Authenticate(Stream stream, string phrase, bool initiator)
    {
        byte[] digest = SHA256.HashData(Bytes(Version + "/password\n" + phrase));
        char[] password = Convert.ToHexString(digest).ToLowerInvariant().ToCharArray();
        CryptographicOperations.ZeroMemory(digest);
        JPakeParticipant local;
        try { local = new JPakeParticipant(Guid.NewGuid().ToString(), password); }
        finally { Array.Clear(password); }
        var first = local.CreateRound1PayloadToSend();
        var x1 = first.KnowledgeProofForX1;
        var x2 = first.KnowledgeProofForX2;
        WriteFields(stream, Version, first.ParticipantId, Hex(first.Gx1), Hex(first.Gx2),
            Hex(x1[0]), Hex(x1[1]), Hex(x2[0]), Hex(x2[1]));
        string[] r1 = ReadFields(stream, 8);
        if (r1[0] != Version || !IsId(r1[1])) throw new InvalidDataException("Неподдерживаемая версия обмена.");
        local.ValidateRound1PayloadReceived(new JPakeRound1Payload(r1[1], Integer(r1[2]), Integer(r1[3]),
            Proof(r1, 4), Proof(r1, 6)));

        var second = local.CreateRound2PayloadToSend();
        var x2s = second.KnowledgeProofForX2s;
        WriteFields(stream, second.ParticipantId, Hex(second.A), Hex(x2s[0]), Hex(x2s[1]));
        string[] r2 = ReadFields(stream, 4);
        local.ValidateRound2PayloadReceived(new JPakeRound2Payload(r2[0], Integer(r2[1]), Proof(r2, 2)));

        BigInteger shared = local.CalculateKeyingMaterial();
        var third = local.CreateRound3PayloadToSend(shared);
        WriteFields(stream, third.ParticipantId, Hex(third.MacTag));
        string[] r3 = ReadFields(stream, 2);
        local.ValidateRound3PayloadReceived(new JPakeRound3Payload(r3[0], Integer(r3[1])), shared);

        byte[] material = shared.ToByteArrayUnsigned();
        byte[] forward = Key(material, Version + "/initiator");
        byte[] backward = Key(material, Version + "/responder");
        try { return new Session(stream, initiator ? forward : backward, initiator ? backward : forward); }
        finally
        {
            CryptographicOperations.ZeroMemory(material);
            CryptographicOperations.ZeroMemory(forward);
            CryptographicOperations.ZeroMemory(backward);
        }
    }

    private static byte[] Key(byte[] material, string purpose) => HKDF.DeriveKey(HashAlgorithmName.SHA256,
        material, 32, info: Bytes(purpose));

    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);

    private static string Hex(BigInteger value) => value.ToString(16);

    private static BigInteger Integer(string value) => Number.IsMatch(value) ? new BigInteger(value, 16)
        : throw new InvalidDataException("Неверное сообщение авторизации.");

    private static BigInteger[] Proof(string[] fields, int start) => [Integer(fields[start]), Integer(fields[start + 1])];

    private static void WriteFields(Stream stream, params string[] fields) => WriteFrame(stream, Bytes(string.Join('\n', fields)));

    private static string[] ReadFields(Stream stream, int count)
    {
        string[] fields = Encoding.ASCII.GetString(ReadFrame(stream, HandshakeLimit)).Split('\n');
        return fields.Length == count ? fields : throw new InvalidDataException("Неверное сообщение авторизации.");
    }

    private static void WriteFrame(Stream stream, byte[] data)
    {
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
        stream.Write(size);
        stream.Write(data);
        stream.Flush();
    }

    private static byte[] ReadFrame(Stream stream, int limit)
    {
        Span<byte> size = stackalloc byte[4];
        stream.ReadExactly(size);
        int length = BinaryPrimitives.ReadInt32BigEndian(size);
        if (length < 0 || length > limit) throw new InvalidDataException("Неверный размер сообщения.");
        var buffer = new byte[length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private sealed class Session(Stream stream, byte[] sendKey, byte[] readKey) : IDisposable
    {
        private readonly AesGcm _send = new(sendKey, Tag);
        private readonly AesGcm _read = new(readKey, Tag);
        private long _sendSequence, _readSequence;

        internal void Write(byte[] plain)
        {
            Span<byte> nonce = stackalloc byte[12];
            nonce.Clear();
            BinaryPrimitives.WriteInt64BigEndian(nonce[4..], _sendSequence++);
            var data = new byte[plain.Length + Tag];
            _send.Encrypt(nonce, plain, data.AsSpan(0, plain.Length), data.AsSpan(plain.Length));
            WriteFrame(stream, data);
        }

        internal byte[] Read(int limit)
        {
            byte[] data = ReadFrame(stream, limit + Tag);
            if (data.Length < Tag) throw new InvalidDataException("Неверный размер сообщения.");
            Span<byte> nonce = stackalloc byte[12];
            nonce.Clear();
            BinaryPrimitives.WriteInt64BigEndian(nonce[4..], _readSequence++);
            var plain = new byte[data.Length - Tag];
            _read.Decrypt(nonce, data.AsSpan(0, plain.Length), data.AsSpan(plain.Length), plain);
            return plain;
        }

        public void Dispose()
        {
            _send.Dispose();
            _read.Dispose();
        }
    }
}
