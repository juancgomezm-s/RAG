using System.Security.Principal;
using System.Text.Json;
using RagWindowsSetup;

var root = Path.GetFullPath(args[0]);
if (Directory.Exists(root)) throw new Exception("Fresh output required");
Directory.CreateDirectory(root);
var checks = new List<object>();
void Check(string name, bool pass) { checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(root, "checks.json"), JsonSerializer.Serialize(checks)); if (!pass) throw new Exception(name); }
var data = Path.Combine(root, "fresh-data");
var file = LocalAccessPolicy.Prepare(data, false);
using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
var grants = doc.RootElement.GetProperty("grants");
using var current = WindowsIdentity.GetCurrent();
Check("new-policy-only-current-Windows-owner", grants.GetArrayLength() == 1 && grants[0].GetProperty("principal").GetString() == current.User!.Value);
Check("new-policy-explicit-recoverable-admin", grants[0].GetProperty("role").GetString() == "administrator" && grants[0].GetProperty("space").GetString() == "*");
var original = File.ReadAllBytes(file);
Check("reinstall-preserves-policy", LocalAccessPolicy.Prepare(data, true) == file && original.SequenceEqual(File.ReadAllBytes(file)));
File.WriteAllText(file, "operator policy requiring Web validation");
Check("never-rewrites-operator-policy", LocalAccessPolicy.Prepare(data, true) == file && File.ReadAllText(file) == "operator policy requiring Web validation");
var legacy = Path.Combine(root, "legacy"); Directory.CreateDirectory(legacy);
var rejected = false; try { LocalAccessPolicy.Prepare(legacy, true); } catch (IOException) { rejected = true; }
Check("legacy-without-policy-fails-before-creating-grants", rejected && !Directory.EnumerateFileSystemEntries(legacy).Any());
File.WriteAllText(Path.Combine(root, "scope.json"), JsonSerializer.Serialize(new { Windows = true, anonymousRuntimeTest = "Required separately with installed Web", existingFilesPreserved = true }));
Console.WriteLine($"PASS {checks.Count} installer policy checks");
