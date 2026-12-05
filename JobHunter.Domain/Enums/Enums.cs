namespace JobHunter.Domain.Enums;

public enum WorkMode { Any = 0, Remote = 1, Hybrid = 2, OnSite = 3 }

public enum EmploymentType { Unknown = 0, FullTime = 1, PartTime = 2, Contract = 3, Internship = 4, Temporary = 5 }

public enum ApplicationStatus
{
    Discovered = 0, Matched = 1, PendingApproval = 2, ReadyToApply = 3,
    Applied = 4, Failed = 5, Rejected = 6, Interview = 7, Offer = 8
}

public enum ApplicationChannel { None = 0, Email = 1, CareerSite = 2, LinkedIn = 3 }

public enum JobSourceKind { Api = 0, AlertEmail = 1, Search = 2, Manual = 3 }

public enum NotificationType { MatchThreshold = 0, SourceProblem = 1, System = 2 }

public enum SearchStatus { Success = 0, Failed = 1, Skipped = 2 }
