// Entry point: a line-oriented REPL over STDIN/STDOUT.
// Each input line is one command; each reply is one or more lines on STDOUT.
// All data is persisted to data.db in the current working directory.
using System.Text;

using KvStore.Cli;
using KvStore.Storage;

const string DataFile = "data.db";

var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };

using Database db = Database.Open(DataFile);
var processor = new CommandProcessor(db);

while (stdin.ReadLine() is string line)
{
    CommandResult result = processor.Execute(line);
    foreach (string output in result.Lines)
    {
        stdout.WriteLine(output);
    }

    if (result.Exit)
    {
        break;
    }
}
