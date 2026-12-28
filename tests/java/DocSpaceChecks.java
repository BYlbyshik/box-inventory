package inventory.boxes;

import java.io.IOException;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

public final class DocSpaceChecks {
    private static class Fake implements DocSpacePath.Folders {
        Map<String, List<DocSpacePath.Child>> tree = new HashMap<>();
        int count, roots, reads;

        public String myDocuments() { roots++; return "10"; }
        public List<DocSpacePath.Child> children(String id) {
            reads++;
            return tree.computeIfAbsent(id, k -> new ArrayList<>());
        }
        public String create(String parent, String name) throws Exception {
            String id = Integer.toString(11 + count++);
            children(parent).add(new DocSpacePath.Child(id, name));
            return id;
        }
    }

    interface Attempt { void run() throws Exception; }

    private static void reject(Class<? extends Exception> expected, Attempt attempt) throws Exception {
        try { attempt.run(); }
        catch (Exception failure) {
            if (expected.isInstance(failure)) return;
            throw failure;
        }
        throw new AssertionError("Expected failure");
    }

    private static void check(boolean ok) { if (!ok) throw new AssertionError(); }

    public static void main(String[] args) throws Exception {
        check(DocSpacePath.authorization(" example-key ").equals("Bearer example-key"));
        check(DocSpacePath.authorization("bearer example-key").equals("Bearer example-key"));
        for (String bad : List.of("", "Bearer ", "key\nheader", "two words", "a\r\nX: b"))
            reject(IllegalArgumentException.class, () -> DocSpacePath.authorization(bad));
        System.out.println("OK  API key validation and Bearer header");

        Fake api = new Fake();
        Fake probe = new Fake();
        check(DocSpacePath.resolve("Коробки/2026", probe, false) == null && probe.count == 0);
        probe.create("10", "Коробки");
        check(DocSpacePath.resolve("коробки", probe, false).equals("11"));
        check(DocSpacePath.resolve("11/2026", probe, false) == null && probe.count == 1);
        System.out.println("OK  Connection checks never create folders");
        check(DocSpacePath.resolve(" ", api).equals("11"));
        check(api.tree.get("10").get(0).title.equals("Коробки"));
        check(DocSpacePath.resolve("коробки", api).equals("11") && api.count == 1);
        check(DocSpacePath.resolve(" Склад \\ Съёмка ", api).equals("13"));
        check(DocSpacePath.resolve("склад/съе\u0308мка", api).equals("13") && api.count == 3);
        check(DocSpacePath.resolve("12/Съёмка", api).equals("13"));
        check(api.roots == 4);
        int before = api.reads;
        check(DocSpacePath.resolve("42", api).equals("42") && before == api.reads && api.roots == 4);
        System.out.println("OK  Default, nested paths, Unicode, numeric IDs and reuse");

        for (String bad : List.of("0", "012", "2147483648", "/bad", "a//b", "a/..", "./x", "x:y", "abc/",
                "a\u0001b", "x".repeat(166), "a/".repeat(16) + "b"))
            reject(IllegalArgumentException.class, () -> DocSpacePath.resolve(bad, api));
        check(api.reads == before && api.roots == 4);
        api.create("10", "КоРоБкИ");
        reject(DocSpacePath.Problem.class, () -> DocSpacePath.resolve("", api));
        Fake concurrent = new Fake() {
            @Override public String create(String parent, String name) throws Exception {
                super.create(parent, name);
                throw new DocSpacePath.Conflict(new IOException("Conflict"));
            }
        };
        check(DocSpacePath.resolve("x", concurrent).equals("11") && concurrent.count == 1);
        Fake duplicate = new Fake() {
            @Override public String create(String parent, String name) throws Exception {
                super.create(parent, name);
                return super.create(parent, name);
            }
        };
        reject(DocSpacePath.Problem.class, () -> DocSpacePath.resolve("x", duplicate));
        Fake failure = new Fake() {
            @Override public String create(String parent, String name) throws Exception {
                throw new DocSpacePath.Conflict(new IOException("Conflict"));
            }
        };
        reject(IOException.class, () -> DocSpacePath.resolve("x", failure));
        System.out.println("OK  Invalid paths fail before writes, duplicates and concurrent setup");
    }
}
