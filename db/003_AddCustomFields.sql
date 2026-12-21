START TRANSACTION;
ALTER TABLE `JobApplications` ADD `CustomFieldsJson` json NULL;

CREATE TABLE `CustomFieldDefinitions` (
    `Id` char(36) NOT NULL,
    `UserId` varchar(255) NOT NULL,
    `Name` varchar(60) NOT NULL,
    `Type` varchar(20) NOT NULL,
    `OptionsJson` text NULL,
    `CreatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_CustomFieldDefinitions_AspNetUsers_UserId` FOREIGN KEY (`UserId`) REFERENCES `AspNetUsers` (`Id`) ON DELETE CASCADE
);

CREATE UNIQUE INDEX `IX_CustomFieldDefinitions_UserId_Name` ON `CustomFieldDefinitions` (`UserId`, `Name`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261221210827_AddCustomFields', '10.0.16');

COMMIT;

