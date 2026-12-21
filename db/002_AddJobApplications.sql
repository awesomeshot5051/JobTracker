START TRANSACTION;
ALTER TABLE `AspNetUsers` MODIFY `LockoutEnd` datetime(6) NULL;

CREATE TABLE `JobApplications` (
    `Id` char(36) NOT NULL,
    `UserId` varchar(255) NOT NULL,
    `Company` varchar(200) NOT NULL,
    `JobTitle` varchar(200) NOT NULL,
    `PostingUrl` varchar(2000) NULL,
    `Source` varchar(100) NULL,
    `Location` varchar(200) NULL,
    `EmploymentType` varchar(20) NOT NULL,
    `WorkArrangement` varchar(20) NOT NULL,
    `PayMin` decimal(12,2) NULL,
    `PayMax` decimal(12,2) NULL,
    `PayPeriod` varchar(20) NULL,
    `PayCurrency` varchar(3) NULL,
    `Status` varchar(20) NOT NULL,
    `DateApplied` date NULL,
    `FollowUpDate` date NULL,
    `Notes` text NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NOT NULL,
    `StatusChangedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `AK_JobApplications_Id_UserId` UNIQUE (`Id`, `UserId`),
    CONSTRAINT `FK_JobApplications_AspNetUsers_UserId` FOREIGN KEY (`UserId`) REFERENCES `AspNetUsers` (`Id`) ON DELETE CASCADE
);

CREATE TABLE `Contacts` (
    `Id` char(36) NOT NULL,
    `UserId` varchar(255) NOT NULL,
    `JobApplicationId` char(36) NOT NULL,
    `Name` varchar(200) NOT NULL,
    `Role` varchar(200) NULL,
    `Email` varchar(254) NULL,
    `Phone` varchar(50) NULL,
    `LinkedInUrl` varchar(500) NULL,
    `CreatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_Contacts_AspNetUsers_UserId` FOREIGN KEY (`UserId`) REFERENCES `AspNetUsers` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_Contacts_JobApplications_JobApplicationId_UserId` FOREIGN KEY (`JobApplicationId`, `UserId`) REFERENCES `JobApplications` (`Id`, `UserId`) ON DELETE CASCADE
);

CREATE TABLE `Interactions` (
    `Id` char(36) NOT NULL,
    `UserId` varchar(255) NOT NULL,
    `JobApplicationId` char(36) NOT NULL,
    `OccurredAt` datetime(6) NOT NULL,
    `Type` varchar(20) NOT NULL,
    `Summary` varchar(4000) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_Interactions_AspNetUsers_UserId` FOREIGN KEY (`UserId`) REFERENCES `AspNetUsers` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_Interactions_JobApplications_JobApplicationId_UserId` FOREIGN KEY (`JobApplicationId`, `UserId`) REFERENCES `JobApplications` (`Id`, `UserId`) ON DELETE CASCADE
);

CREATE INDEX `IX_Contacts_JobApplicationId_UserId` ON `Contacts` (`JobApplicationId`, `UserId`);

CREATE INDEX `IX_Contacts_UserId_JobApplicationId` ON `Contacts` (`UserId`, `JobApplicationId`);

CREATE INDEX `IX_Interactions_JobApplicationId_UserId` ON `Interactions` (`JobApplicationId`, `UserId`);

CREATE INDEX `IX_Interactions_UserId_JobApplicationId_OccurredAt` ON `Interactions` (`UserId`, `JobApplicationId`, `OccurredAt`);

CREATE INDEX `IX_JobApplications_UserId_DateApplied` ON `JobApplications` (`UserId`, `DateApplied`);

CREATE INDEX `IX_JobApplications_UserId_FollowUpDate` ON `JobApplications` (`UserId`, `FollowUpDate`);

CREATE INDEX `IX_JobApplications_UserId_Status` ON `JobApplications` (`UserId`, `Status`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261221210550_AddJobApplications', '10.0.16');

COMMIT;

