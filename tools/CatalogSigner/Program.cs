using System.Security.Cryptography;
using Atoll.Core.Plugins;
using Atoll.Core.Security;

// Signs the plugin catalog with the owner's key (docs/SECURITY.md, S4).
//
//   dotnet run --project tools/CatalogSigner -- new-key          make the key (once); prints the public key for the IDE
//   dotnet run --project tools/CatalogSigner -- public           print the public key again
//   dotnet run --project tools/CatalogSigner -- sign <index.json> write <index.json>.sig next to it
//   dotnet run --project tools/CatalogSigner -- backup <file>    copy of the key, encrypted with a password (keep it offline)
//   dotnet run --project tools/CatalogSigner -- restore <file>   put a backup back (a new computer)
//
// The private key lives in Windows Credential Manager ("Учётные данные Windows", encrypted by Windows for this
// user), never in a file of the repository. Lost without a backup, it can only be replaced by a new key, which
// needs a new IDE release (the public key is built into the IDE).

const string SecretName = "Atoll/catalog-signing-key";

if (!OperatingSystem.IsWindows())
{
    return Fail("нужна Windows: ключ хранится в «Учётных данных Windows»");
}

var store = new WindowsSecretStore();
var command = args.Length > 0 ? args[0] : "";
try
{
    switch (command)
    {
        case "new-key":
            if (store.Get(SecretName) is not null)
            {
                return Fail("ключ уже есть. Новый ключ — только вместе с новым выпуском IDE (старые IDE его не знают). Сначала удалите старый в «Учётных данных Windows», если это точно нужно.");
            }

            using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                store.Set(SecretName, Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
                Console.WriteLine("Ключ создан и сохранён в «Учётных данных Windows» (" + SecretName + ").");
                PrintPublic(key);
                Console.WriteLine();
                Console.WriteLine("Сделайте резервную копию: dotnet run --project tools/CatalogSigner -- backup <файл на флешке>");
            }

            return 0;

        case "public":
            using (var key = Load(store))
            {
                PrintPublic(key);
            }

            return 0;

        case "sign" when args.Length == 2:
            using (var key = Load(store))
            {
                var index = File.ReadAllBytes(args[1]);
                var signature = CatalogSignature.Create(index, key);
                if (CatalogSignature.Verify(index, signature, [CatalogSignature.PublicKeyText(key)]) is { } problem)
                {
                    return Fail("подпись не проверилась: " + problem);
                }

                File.WriteAllText(args[1] + CatalogSignature.Suffix, signature);
                Console.WriteLine($"Подписано: {args[1]}{CatalogSignature.Suffix} (ключ {CatalogSignature.KeyId(key.ExportSubjectPublicKeyInfo())})");
            }

            return 0;

        case "backup" when args.Length == 2:
            using (var key = Load(store))
            {
                var password = ReadPassword("Пароль для копии (не меньше 12 символов): ");
                if (password.Length < 12 || password != ReadPassword("Ещё раз: "))
                {
                    return Fail("пароль короче 12 символов или не совпал");
                }

                var pem = key.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
                File.WriteAllText(args[1], pem);
                Console.WriteLine($"Копия ключа: {args[1]}. Храните её вне этого компьютера (флешка, менеджер паролей), пароль — отдельно.");
            }

            return 0;

        case "restore" when args.Length == 2:
            if (store.Get(SecretName) is not null)
            {
                return Fail("ключ уже есть на этом компьютере");
            }

            using (var key = ECDsa.Create())
            {
                key.ImportFromEncryptedPem(File.ReadAllText(args[1]), ReadPassword("Пароль копии: "));
                store.Set(SecretName, Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
                Console.WriteLine("Ключ восстановлен.");
                PrintPublic(key);
            }

            return 0;

        default:
            Console.WriteLine("Команды: new-key | public | sign <index.json> | backup <файл> | restore <файл>");
            return 2;
    }
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or System.ComponentModel.Win32Exception)
{
    return Fail(ex.Message);
}

static ECDsa Load(WindowsSecretStore store)
{
    var secret = store.Get(SecretName) ?? throw new IOException("ключа нет: сначала new-key (или restore из копии)");
    var key = ECDsa.Create();
    key.ImportPkcs8PrivateKey(Convert.FromBase64String(secret), out _);
    return key;
}

static void PrintPublic(ECDsa key)
{
    Console.WriteLine($"Открытый ключ ({CatalogSignature.KeyId(key.ExportSubjectPublicKeyInfo())}) — для CatalogSignature.TrustedKeys:");
    Console.WriteLine(CatalogSignature.PublicKeyText(key));
}

static string ReadPassword(string prompt)
{
    Console.Write(prompt);
    var text = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return text.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            if (text.Length > 0)
            {
                text.Length--;
            }
        }
        else if (!char.IsControl(key.KeyChar))
        {
            text.Append(key.KeyChar);
        }
    }
}

static int Fail(string message)
{
    Console.Error.WriteLine("Ошибка: " + message);
    return 1;
}
