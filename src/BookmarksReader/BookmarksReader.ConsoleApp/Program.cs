using BookmarksReader.ConsoleApp.Cli;

// The whole application logic lives in TaskManager; the console implementation is the only
// platform-specific detail that is wired up here.
return new TaskManager(new ConsoleUserInterface()).Run(args);
