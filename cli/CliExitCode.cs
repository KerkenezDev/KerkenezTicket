namespace KerkenezTicket.CLI
{
    internal static class CliExitCode
    {
        public const int Success = 0;
        public const int GeneralError = 1;
        public const int InvalidArguments = 2;
        public const int NotFound = 3;
        public const int FileNotFound = 4;
        public const int ConflictOrLocked = 5;
    }
}
