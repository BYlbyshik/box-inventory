package inventory.boxes;

import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.Semaphore;
import java.util.concurrent.TimeUnit;
import java.util.function.Consumer;

final class MeshNode implements AutoCloseable {
    private static final long ANNOUNCE_MS = 3_000, RETRY_MS = 6_000;
    private final String phrase;
    private final MeshProtocol.Journal journal;
    private final Consumer<Boolean> complete;
    private final DatagramSocket discovery;
    private final ServerSocket server;
    private final String instance = UUID.randomUUID().toString();
    private final Set<Socket> sessions = ConcurrentHashMap.newKeySet();
    private final Semaphore incoming = new Semaphore(3), outgoing = new Semaphore(2);
    private final ExecutorService exchanges = Executors.newFixedThreadPool(5);
    private final ScheduledExecutorService timeouts = Executors.newSingleThreadScheduledExecutor();
    private final Map<InetAddress, Long> attempts = new LinkedHashMap<>();
    private volatile long nextAnnouncement;
    private volatile boolean closed;
    private volatile List<InterfaceAddress> local = Collections.emptyList();

    MeshNode(String phrase, MeshProtocol.Journal journal, Consumer<Boolean> complete) throws IOException {
        this.phrase = phrase;
        this.journal = journal;
        this.complete = complete;
        server = new ServerSocket();
        DatagramSocket socket = null;
        try {
            server.bind(new InetSocketAddress(InetAddress.getByName("0.0.0.0"), 0), 8);
            socket = new DatagramSocket(null);
            socket.setReuseAddress(true);
            socket.setBroadcast(true);
            socket.setSoTimeout(700);
            socket.bind(new InetSocketAddress(InetAddress.getByName("0.0.0.0"), MeshProtocol.DISCOVERY_PORT));
            discovery = socket;
        } catch (IOException error) {
            if (socket != null) socket.close();
            server.close();
            throw error;
        }
    }

    void start() {
        new Thread(this::discover, "Boxes mesh discovery").start();
        new Thread(this::listen, "Boxes mesh listener").start();
    }

    void poke() { nextAnnouncement = 0; }

    private void discover() {
        byte[] offer = (MeshProtocol.VERSION + " " + instance + " " + server.getLocalPort())
                .getBytes(StandardCharsets.US_ASCII);
        while (!closed) {
            if (now() >= nextAnnouncement) {
                nextAnnouncement = now() + ANNOUNCE_MS;
                try { announce(offer); } catch (IOException ignored) { }
            }
            var packet = new DatagramPacket(new byte[128], 128);
            try {
                discovery.receive(packet);
                offerReceived(packet);
            } catch (SocketTimeoutException ignored) {
                // Wake regularly to advertise again and notice network changes.
            } catch (IOException stopped) { if (closed) return; }
        }
    }

    private void announce(byte[] message) throws IOException {
        List<InterfaceAddress> addresses = new ArrayList<>();
        Set<InetAddress> destinations = new HashSet<>();
        for (var interfaces = NetworkInterface.getNetworkInterfaces(); interfaces != null && interfaces.hasMoreElements();) {
            NetworkInterface nic = interfaces.nextElement();
            if (!nic.isUp() || nic.isLoopback()) continue;
            for (InterfaceAddress address : nic.getInterfaceAddresses()) {
                if (!(address.getAddress() instanceof Inet4Address) || address.getBroadcast() == null) continue;
                addresses.add(address);
                destinations.add(address.getBroadcast());
            }
        }
        local = addresses;
        for (InetAddress destination : destinations) {
            try { discovery.send(new DatagramPacket(message, message.length, destination, MeshProtocol.DISCOVERY_PORT)); }
            catch (IOException ignored) { }
        }
    }

    private boolean isLocal(InetAddress peer) {
        if (!(peer instanceof Inet4Address)) return false;
        int remote = intAddress(peer);
        for (InterfaceAddress own : local) {
            int bits = own.getNetworkPrefixLength();
            if (bits > 0 && bits <= 32) {
                int mask = -1 << (32 - bits);
                if ((remote & mask) == (intAddress(own.getAddress()) & mask)) return true;
            }
        }
        return false;
    }

    private static int intAddress(InetAddress address) {
        return java.nio.ByteBuffer.wrap(address.getAddress()).getInt();
    }

    private void offerReceived(DatagramPacket packet) {
        InetAddress peer = packet.getAddress();
        if (!isLocal(peer)) return;
        String[] parts = new String(packet.getData(), packet.getOffset(), packet.getLength(), StandardCharsets.US_ASCII).split(" ");
        if (parts.length != 3 || !MeshProtocol.VERSION.equals(parts[0]) || !MeshProtocol.isId(parts[1])
                || instance.equals(parts[1])) return;
        try {
            int port = Integer.parseInt(parts[2]);
            if (port < 1 || port > 65535) return;
            long time = now();
            if (attempts.containsKey(peer) && time - attempts.get(peer) < RETRY_MS) return;
            if (attempts.size() >= 128) attempts.values().removeIf(previous -> time - previous >= RETRY_MS);
            if (attempts.size() >= 128 || !outgoing.tryAcquire()) return;
            attempts.put(peer, time);
            submit(new Socket(), new InetSocketAddress(peer, port), outgoing);
        } catch (NumberFormatException ignored) { }
    }

    private void listen() {
        while (!closed) {
            try {
                Socket socket = server.accept();
                if (isLocal(socket.getInetAddress()) && incoming.tryAcquire()) submit(socket, null, incoming);
                else socket.close();
            } catch (IOException error) { return; }
        }
    }

    private void submit(Socket socket, InetSocketAddress target, Semaphore slots) {
        sessions.add(socket);
        try {
            exchanges.execute(() -> {
                boolean success = false;
                java.util.concurrent.ScheduledFuture<?> deadline = null;
                try (Socket connection = socket) {
                    if (closed) return;
                    deadline = timeouts.schedule(() -> closeSocket(connection), 3, TimeUnit.MINUTES);
                    if (target != null) connection.connect(target, 3_000);
                    MeshProtocol.exchange(connection, phrase, target != null, journal);
                    success = true;
                } catch (Exception ignored) {
                    // Devices with a different phrase never enter the journal exchange.
                } finally {
                    if (deadline != null) deadline.cancel(false);
                    sessions.remove(socket);
                    slots.release();
                    if (!closed) complete.accept(success);
                }
            });
        } catch (java.util.concurrent.RejectedExecutionException ignored) {
            sessions.remove(socket);
            closeSocket(socket);
            slots.release();
        }
    }

    private static long now() { return TimeUnit.NANOSECONDS.toMillis(System.nanoTime()); }

    private static void closeSocket(Socket socket) { try { socket.close(); } catch (IOException ignored) { } }

    @Override public void close() {
        closed = true;
        discovery.close();
        try { server.close(); } catch (IOException ignored) { }
        for (Socket session : sessions) closeSocket(session);
        exchanges.shutdownNow();
        timeouts.shutdownNow();
    }
}
