START TRANSACTION;
CREATE INDEX `IX_CustomFieldDefinitions_UserId` ON `CustomFieldDefinitions` (`UserId`);

DROP INDEX IX_CustomFieldDefinitions_UserId_Name ON CustomFieldDefinitions;

ALTER TABLE `JobApplications` MODIFY `Source` text NULL;

ALTER TABLE `JobApplications` MODIFY `PostingUrl` text NULL;

ALTER TABLE `JobApplications` MODIFY `Notes` mediumtext NULL;

ALTER TABLE `JobApplications` MODIFY `Location` text NULL;

ALTER TABLE `JobApplications` MODIFY `JobTitle` text NOT NULL;

ALTER TABLE `JobApplications` DROP CONSTRAINT IF EXISTS `CustomFieldsJson`;

ALTER TABLE `JobApplications` MODIFY `CustomFieldsJson` mediumtext NULL;

ALTER TABLE `JobApplications` MODIFY `Company` text NOT NULL;

ALTER TABLE `JobApplications` ADD `Pay` text NULL;

ALTER TABLE `Interactions` MODIFY `Summary` text NOT NULL;

ALTER TABLE `CustomFieldDefinitions` MODIFY `Name` text NOT NULL;

ALTER TABLE `Contacts` MODIFY `Role` text NULL;

ALTER TABLE `Contacts` MODIFY `Phone` text NULL;

ALTER TABLE `Contacts` MODIFY `Name` text NOT NULL;

ALTER TABLE `Contacts` MODIFY `LinkedInUrl` text NULL;

ALTER TABLE `Contacts` MODIFY `Email` text NULL;

ALTER TABLE `AspNetUsers` ADD `FollowUpReminders` tinyint(1) NOT NULL DEFAULT FALSE;

ALTER TABLE `AspNetUsers` ADD `LastReminderSentAt` datetime(6) NULL;

CREATE TABLE `UserVaults` (
    `UserId` varchar(255) NOT NULL,
    `FormatVersion` int NOT NULL,
    `TracksPassword` tinyint(1) NOT NULL,
    `PassphraseSalt` varbinary(16) NOT NULL,
    `KdfMemoryKiB` int NOT NULL,
    `KdfIterations` int NOT NULL,
    `KdfParallelism` int NOT NULL,
    `PassphraseWrappedKey` varchar(512) NOT NULL,
    `RecoveryWrappedKey` varchar(512) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `PassphraseChangedAt` datetime(6) NOT NULL,
    `RecoveryKeyCreatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`UserId`),
    CONSTRAINT `FK_UserVaults_AspNetUsers_UserId` FOREIGN KEY (`UserId`) REFERENCES `AspNetUsers` (`Id`) ON DELETE CASCADE
);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261222150016_AddEncryptionVault', '10.0.16');

COMMIT;

