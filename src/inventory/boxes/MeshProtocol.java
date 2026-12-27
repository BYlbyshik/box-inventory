package inventory.boxes;

import org.bouncycastle.crypto.agreement.jpake.JPAKEParticipant;
import org.bouncycastle.crypto.agreement.jpake.JPAKERound1Payload;
import org.bouncycastle.crypto.agreement.jpake.JPAKERound2Payload;
import org.bouncycastle.crypto.agreement.jpake.JPAKERound3Payload;
import org.bouncycastle.crypto.digests.SHA256Digest;
import org.bouncycastle.crypto.generators.HKDFBytesGenerator;
import org.bouncycastle.crypto.params.HKDFParameters;
import org.bouncycastle.util.BigIntegers;
import org.bouncycastle.util.encoders.Hex;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.math.BigInteger;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.text.Normalizer;
import java.util.Arrays;
import java.util.Set;
import java.util.TreeSet;
import java.util.UUID;
import java.util.regex.Pattern;

import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

final class MeshProtocol {
    static final int DISCOVERY_PORT = 48436;
    static final String VERSION = "boxinventory-mesh/1";
    private static final int HANDSHAKE_LIMIT = 12 * 1024;
    private static final int MAX_IDS = 250_000;
    private static final int ID_LIST_LIMIT = MAX_IDS * 37;
    private static final int RECORD_LIMIT = 7 * 1024 * 1024;
    private static final int TAG = 16, ID_LENGTH = 36;
    private static final byte[] RECEIVED = {1};
    private static final Pattern ID = Pattern.compile("[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}");
    private static final Pattern NUMBER = Pattern.compile("-?[0-9a-f]{1,768}");

    interface Journal {
        Set<String> ids() throws Exception;
        byte[] read(String id) throws Exception;
        void accept(String id, byte[] payload) throws Exception;
    }

    static String phrase(String value) {
        String normalized = Normalizer.normalize(value, Normalizer.Form.NFC);
        if (normalized.isEmpty() || normalized.length() > 256)
            throw new IllegalArgumentException("Введите фразу длиной от 1 до 256 символов");
        return normalized;
    }

    static boolean isId(String value) { return ID.matcher(value).matches(); }

    static void exchange(Socket socket, String phrase, boolean initiator, Journal journal) throws Exception {
        socket.setSoTimeout(20_000);
        var input = new DataInputStream(new BufferedInputStream(socket.getInputStream()));
        var output = new DataOutputStream(new BufferedOutputStream(socket.getOutputStream()));
        Session session = authenticate(input, output, phrase, initiator);
        Set<String> local = new TreeSet<>(journal.ids());
        if (local.size() > MAX_IDS) throw new IOException("Слишком много изменений");
        Set<String> remote;
        if (initiator) {
            session.write(bytes(String.join("\n", local)));
            remote = readIds(session);
        } else {
            remote = readIds(session);
            session.write(bytes(String.join("\n", local)));
        }
        Set<String> send = new TreeSet<>(local);
        Set<String> receive = new TreeSet<>(remote);
        send.removeAll(remote);
        receive.removeAll(local);
        if (initiator) {
            transmit(session, journal, send);
            ingest(session, journal, receive);
        } else {
            ingest(session, journal, receive);
            transmit(session, journal, send);
        }
        session.write(RECEIVED);
        if (!Arrays.equals(RECEIVED, session.read(1))) throw new IOException("Обмен не завершён");
    }

    private static Set<String> readIds(Session session) throws Exception {
        String text = new String(session.read(ID_LIST_LIMIT), StandardCharsets.US_ASCII);
        Set<String> ids = new TreeSet<>();
        if (!text.isEmpty()) {
            for (String id : text.split("\n", -1)) {
                if (!isId(id) || !ids.add(id) || ids.size() > MAX_IDS) throw new IOException("Неверный список изменений");
            }
        }
        return ids;
    }

    private static void transmit(Session session, Journal journal, Set<String> send) throws Exception {
        for (String id : send) {
            byte[] payload = journal.read(id);
            if (payload.length > RECORD_LIMIT) throw new IOException("Слишком большой файл синхронизации");
            session.write(ByteBuffer.allocate(ID_LENGTH + payload.length).put(bytes(id)).put(payload).array());
        }
    }

    private static void ingest(Session session, Journal journal, Set<String> receive) throws Exception {
        for (String id : receive) {
            byte[] payload = session.read(ID_LENGTH + RECORD_LIMIT);
            if (payload.length <= ID_LENGTH || !id.equals(new String(payload, 0, ID_LENGTH, StandardCharsets.US_ASCII)))
                throw new IOException("Получен неожиданный файл синхронизации");
            journal.accept(id, Arrays.copyOfRange(payload, ID_LENGTH, payload.length));
        }
    }

    private static Session authenticate(DataInputStream input, DataOutputStream output,
                                        String phrase, boolean initiator) throws Exception {
        byte[] digest = MessageDigest.getInstance("SHA-256").digest(bytes(VERSION + "/password\n" + phrase));
        char[] password = Hex.toHexString(digest).toCharArray();
        Arrays.fill(digest, (byte) 0);
        JPAKEParticipant local;
        try { local = new JPAKEParticipant(UUID.randomUUID().toString(), password); }
        finally { Arrays.fill(password, '\0'); }
        var first = local.createRound1PayloadToSend();
        BigInteger[] x1 = first.getKnowledgeProofForX1(), x2 = first.getKnowledgeProofForX2();
        writeFields(output, VERSION, first.getParticipantId(), hex(first.getGx1()), hex(first.getGx2()),
                hex(x1[0]), hex(x1[1]), hex(x2[0]), hex(x2[1]));
        String[] r1 = readFields(input, 8);
        if (!VERSION.equals(r1[0]) || !isId(r1[1])) throw new IOException("Неподдерживаемая версия обмена");
        local.validateRound1PayloadReceived(new JPAKERound1Payload(r1[1], number(r1[2]), number(r1[3]),
                proof(r1, 4), proof(r1, 6)));

        var second = local.createRound2PayloadToSend();
        BigInteger[] x2s = second.getKnowledgeProofForX2s();
        writeFields(output, second.getParticipantId(), hex(second.getA()), hex(x2s[0]), hex(x2s[1]));
        String[] r2 = readFields(input, 4);
        local.validateRound2PayloadReceived(new JPAKERound2Payload(r2[0], number(r2[1]), proof(r2, 2)));

        BigInteger shared = local.calculateKeyingMaterial();
        var third = local.createRound3PayloadToSend(shared);
        writeFields(output, third.getParticipantId(), hex(third.getMacTag()));
        String[] r3 = readFields(input, 2);
        local.validateRound3PayloadReceived(new JPAKERound3Payload(r3[0], number(r3[1])), shared);

        byte[] keyMaterial = BigIntegers.asUnsignedByteArray(shared);
        try {
            SecretKeySpec forward = key(keyMaterial, VERSION + "/initiator");
            SecretKeySpec backward = key(keyMaterial, VERSION + "/responder");
            return new Session(input, output, initiator ? forward : backward, initiator ? backward : forward);
        } finally { Arrays.fill(keyMaterial, (byte) 0); }
    }

    private static byte[] bytes(String value) { return value.getBytes(StandardCharsets.UTF_8); }

    private static String hex(BigInteger value) { return value.toString(16); }

    private static BigInteger number(String value) throws IOException {
        if (!NUMBER.matcher(value).matches()) throw new IOException("Неверное сообщение авторизации");
        return new BigInteger(value, 16);
    }

    private static BigInteger[] proof(String[] fields, int start) throws IOException {
        return new BigInteger[]{number(fields[start]), number(fields[start + 1])};
    }

    private static SecretKeySpec key(byte[] material, String purpose) {
        var generator = new HKDFBytesGenerator(new SHA256Digest());
        generator.init(new HKDFParameters(material, null, bytes(purpose)));
        byte[] raw = new byte[32];
        generator.generateBytes(raw, 0, raw.length);
        try { return new SecretKeySpec(raw, "AES"); }
        finally { Arrays.fill(raw, (byte) 0); }
    }

    private static void writeFields(DataOutputStream output, String... fields) throws IOException {
        writeFrame(output, bytes(String.join("\n", fields)));
    }

    private static String[] readFields(DataInputStream input, int count) throws IOException {
        String[] fields = new String(readFrame(input, HANDSHAKE_LIMIT), StandardCharsets.US_ASCII).split("\n", -1);
        if (fields.length != count) throw new IOException("Неверное сообщение авторизации");
        return fields;
    }

    private static void writeFrame(DataOutputStream output, byte[] data) throws IOException {
        output.writeInt(data.length);
        output.write(data);
        output.flush();
    }

    private static byte[] readFrame(DataInputStream input, int limit) throws IOException {
        int size = input.readInt();
        if (size < 0 || size > limit) throw new IOException("Неверный размер сообщения");
        byte[] data = new byte[size];
        input.readFully(data);
        return data;
    }

    private static final class Session {
        private final DataInputStream input;
        private final DataOutputStream output;
        private final SecretKeySpec sendKey, readKey;
        private long sendSequence, readSequence;

        private Session(DataInputStream input, DataOutputStream output, SecretKeySpec sendKey, SecretKeySpec readKey) {
            this.input = input;
            this.output = output;
            this.sendKey = sendKey;
            this.readKey = readKey;
        }

        void write(byte[] plain) throws Exception {
            writeFrame(output, cipher(Cipher.ENCRYPT_MODE, sendKey, sendSequence++).doFinal(plain));
        }

        byte[] read(int limit) throws Exception {
            return cipher(Cipher.DECRYPT_MODE, readKey, readSequence++).doFinal(readFrame(input, limit + TAG));
        }

        private static Cipher cipher(int operation, SecretKeySpec key, long sequence) throws Exception {
            byte[] nonce = ByteBuffer.allocate(12).putInt(0).putLong(sequence).array();
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(operation, key, new GCMParameterSpec(TAG * 8, nonce));
            return cipher;
        }
    }
}
