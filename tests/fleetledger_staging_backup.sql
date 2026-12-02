-- MySQL dump 10.13  Distrib 8.0.43, for Win64 (x86_64)
--
-- Host: localhost    Database: fleetledger_staging
-- ------------------------------------------------------
-- Server version	8.0.43

/*!40101 SET @OLD_CHARACTER_SET_CLIENT=@@CHARACTER_SET_CLIENT */;
/*!40101 SET @OLD_CHARACTER_SET_RESULTS=@@CHARACTER_SET_RESULTS */;
/*!40101 SET @OLD_COLLATION_CONNECTION=@@COLLATION_CONNECTION */;
/*!50503 SET NAMES utf8mb4 */;
/*!40103 SET @OLD_TIME_ZONE=@@TIME_ZONE */;
/*!40103 SET TIME_ZONE='+00:00' */;
/*!40014 SET @OLD_UNIQUE_CHECKS=@@UNIQUE_CHECKS, UNIQUE_CHECKS=0 */;
/*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */;
/*!40101 SET @OLD_SQL_MODE=@@SQL_MODE, SQL_MODE='NO_AUTO_VALUE_ON_ZERO' */;
/*!40111 SET @OLD_SQL_NOTES=@@SQL_NOTES, SQL_NOTES=0 */;

--
-- Table structure for table `__efmigrationshistory`
--

DROP TABLE IF EXISTS `__efmigrationshistory`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `__efmigrationshistory` (
  `MigrationId` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ProductVersion` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  PRIMARY KEY (`MigrationId`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `__efmigrationshistory`
--

LOCK TABLES `__efmigrationshistory` WRITE;
/*!40000 ALTER TABLE `__efmigrationshistory` DISABLE KEYS */;
INSERT INTO `__efmigrationshistory` VALUES ('20260922072012_InitialCreate','8.0.13'),('20260923065956_AddFuelLitresToExpense','8.0.13'),('20260923113532_AddAssignmentStatusAndAudit','8.0.13'),('20260924061140_AddMpesaTransactionsTable','8.0.13'),('20260928083738_AddUserRole','8.0.13');
/*!40000 ALTER TABLE `__efmigrationshistory` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `audit_logs`
--

DROP TABLE IF EXISTS `audit_logs`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `audit_logs` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Action` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Entity` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `EntityId` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PreviousValue` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `NewValue` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `PerformedBy` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Timestamp` datetime(6) NOT NULL,
  `Description` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_audit_logs_Timestamp` (`Timestamp`)
) ENGINE=InnoDB AUTO_INCREMENT=338 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `audit_logs`
--

LOCK TABLES `audit_logs` WRITE;
/*!40000 ALTER TABLE `audit_logs` DISABLE KEYS */;
INSERT INTO `audit_logs` VALUES (1,'BackupCreated','Backup','startup_backup_20260922_133705.flb',NULL,'4.5 KB','SystemStartup','2026-09-22 13:37:05.859711','Database backup created successfully (4.5 KB, Encrypted: False).','2026-09-22 13:37:05.859520',NULL),(2,'BackupCreated','Backup','startup_backup_20260922_134105.flb',NULL,'4.6 KB','SystemStartup','2026-09-22 13:41:05.405640','Database backup created successfully (4.6 KB, Encrypted: False).','2026-09-22 13:41:05.405288',NULL),(3,'BackupCreated','Backup','startup_backup_20260923_052645.flb',NULL,'4.7 KB','SystemStartup','2026-09-23 05:26:46.231736','Database backup created successfully (4.7 KB, Encrypted: False).','2026-09-23 05:26:46.231408',NULL),(4,'BackupCreated','Backup','startup_backup_20260923_063141.flb',NULL,'4.7 KB','ServerScheduledJob','2026-09-23 06:31:41.489897','Database backup created successfully (4.7 KB, Encrypted: False).','2026-09-23 06:31:41.489569',NULL),(5,'OwnerInitialized','Owner','1',NULL,'admin','admin','2026-09-23 06:37:51.222500','Initial owner account \'admin\' created during first-run setup.','2026-09-23 06:37:51.222499',NULL),(6,'BackupCreated','Backup','startup_backup_20260923_070739.flb',NULL,'5.6 KB','ServerScheduledJob','2026-09-23 07:07:39.629277','Database backup created successfully (5.6 KB, Encrypted: False).','2026-09-23 07:07:39.628899',NULL),(7,'BackupCreated','Backup','startup_backup_20260923_095611.flb',NULL,'5.7 KB','ServerScheduledJob','2026-09-23 09:56:12.285586','Database backup created successfully (5.7 KB, Encrypted: False).','2026-09-23 09:56:12.285340',NULL),(8,'BackupCreated','Backup','startup_backup_20260923_101601.flb',NULL,'5.7 KB','ServerScheduledJob','2026-09-23 10:16:02.752349','Database backup created successfully (5.7 KB, Encrypted: False).','2026-09-23 10:16:02.751936',NULL),(9,'BackupCreated','Backup','startup_backup_20260923_112549.flb',NULL,'5.8 KB','ServerScheduledJob','2026-09-23 11:25:50.304682','Database backup created successfully (5.8 KB, Encrypted: False).','2026-09-23 11:25:50.304386',NULL),(10,'BackupCreated','Backup','startup_backup_20260923_113822.flb',NULL,'5.8 KB','ServerScheduledJob','2026-09-23 11:38:22.635573','Database backup created successfully (5.8 KB, Encrypted: False).','2026-09-23 11:38:22.635108',NULL),(11,'BackupCreated','Backup','startup_backup_20260923_114209.flb',NULL,'5.9 KB','ServerScheduledJob','2026-09-23 11:42:10.327968','Database backup created successfully (5.9 KB, Encrypted: False).','2026-09-23 11:42:10.327616',NULL),(12,'BackupCreated','Backup','startup_backup_20260923_115101.flb',NULL,'5.9 KB','ServerScheduledJob','2026-09-23 11:51:01.402170','Database backup created successfully (5.9 KB, Encrypted: False).','2026-09-23 11:51:01.401969',NULL),(13,'BackupCreated','Backup','startup_backup_20260923_115308.flb',NULL,'5.9 KB','ServerScheduledJob','2026-09-23 11:53:09.167006','Database backup created successfully (5.9 KB, Encrypted: False).','2026-09-23 11:53:09.166817',NULL),(14,'BackupCreated','Backup','startup_backup_20260923_115440.flb',NULL,'6.0 KB','ServerScheduledJob','2026-09-23 11:54:40.866104','Database backup created successfully (6.0 KB, Encrypted: False).','2026-09-23 11:54:40.865895',NULL),(15,'BackupCreated','Backup','startup_backup_20260923_115754.flb',NULL,'6.0 KB','ServerScheduledJob','2026-09-23 11:57:54.448966','Database backup created successfully (6.0 KB, Encrypted: False).','2026-09-23 11:57:54.448778',NULL),(16,'RemoveDriverAlias','DriverPaymentName','5','P MWANGI',NULL,'Owner','2026-09-23 12:36:18.118921','Removed alias \'P MWANGI\' for driver ID 2','2026-09-23 12:36:18.118920',NULL),(17,'BackupCreated','Backup','startup_backup_20260923_131442.flb',NULL,'6.1 KB','ServerScheduledJob','2026-09-23 13:14:43.311621','Database backup created successfully (6.1 KB, Encrypted: False).','2026-09-23 13:14:43.311246',NULL),(18,'DriverAssignmentDecommissionEnded','DriverVehicleAssignment','3','Status: Active','Status: Ended (End Date: 2026-09-22)','Owner','2026-09-23 13:17:45.858781','Ended driver assignment for Peter Mwangi on KDA 123A because vehicle transitioned to Decommissioned.','2026-09-23 13:17:45.858780',NULL),(19,'ChangeVehicleStatus','Vehicle','1','Active','Decommissioned','Owner','2026-09-23 13:17:45.975936','Status changed from Active to Decommissioned effective 2026-09-23. Changed By: Owner. Reason: Decommission test','2026-09-23 13:17:45.975935',NULL),(20,'ChangeVehicleStatus','Vehicle','1','Decommissioned','Active','Owner','2026-09-23 13:20:31.682455','Recommissioned from Decommissioned to Active effective 2026-09-23. Previous driver is NOT restored; owner must explicitly assign a driver. Reason: Recommission test','2026-09-23 13:20:31.682454',NULL),(21,'DriverAssigned','DriverVehicleAssignment','5',NULL,'Driver: Peter Mwangi (2) -> Vehicle: KDA 123A (1)','Owner','2026-09-23 13:21:10.110009','Assigned Peter Mwangi to KDA 123A from 2026-09-23 (Target: 10,000.00)','2026-09-23 13:21:10.110008',NULL),(22,'DriverAssignmentUpdated','DriverVehicleAssignment','2','Dates: 2026-07-01 to Present, Target: 9,800.00','Dates: 2026-07-01 to Present, Target: 9,800.00, Status: Active','Owner','2026-09-23 13:43:25.646545','Assignment #2 updated for John Kamau on KCB 456B.','2026-09-23 13:43:25.646544',NULL),(23,'BackupCreated','Backup','startup_backup_20260923_135252.flb',NULL,'6.6 KB','ServerScheduledJob','2026-09-23 13:52:52.444595','Database backup created successfully (6.6 KB, Encrypted: False).','2026-09-23 13:52:52.444387',NULL),(24,'BackupCreated','Backup','startup_backup_20260924_064433.flb',NULL,'7.1 KB','ServerScheduledJob','2026-09-24 06:44:34.094213','Database backup created successfully (7.1 KB, Encrypted: False).','2026-09-24 06:44:34.094007',NULL),(25,'FailedLoginAttempt','Owner',NULL,NULL,NULL,'System','2026-09-24 06:46:49.089017','Failed login for unknown username \'adminadmin\'.','2026-09-24 06:46:49.089016',NULL),(26,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-09-24 06:49:26.756451','Invalid password entered for \'admin\'.','2026-09-24 06:49:26.756450',NULL),(27,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-09-24 06:50:22.271167','Invalid password entered for \'admin\'.','2026-09-24 06:50:22.271166',NULL),(28,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-24 06:50:23.493924','Owner \'admin\' logged in successfully.','2026-09-24 06:50:23.493924',NULL),(29,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-09-24 06:50:24.994187','Invalid password entered for \'admin\'.','2026-09-24 06:50:24.994187',NULL),(30,'BackupCreated','Backup','fleetledger_backup_20260924_070540.flb',NULL,'8.1 KB','admin','2026-09-24 07:05:40.704660','Database backup created successfully (8.1 KB, Encrypted: False).','2026-09-24 07:05:40.704660',NULL),(31,'CreateVehicle','Vehicle','5',NULL,'KXX 266X (Toyota HiAce)','Owner','2026-09-24 07:07:14.965909','Registered new matatu KXX 266X','2026-09-24 07:07:14.965909',NULL),(32,'BackupCreated','Backup','startup_backup_20260924_074441.flb',NULL,'8.6 KB','ServerScheduledJob','2026-09-24 07:44:41.841007','Database backup created successfully (8.6 KB, Encrypted: False).','2026-09-24 07:44:41.840787',NULL),(33,'PaymentAllocated','PaymentAllocation','1',NULL,'Allocated KES 3,000.00 to KCB 456B for 2026-09-24','Owner','2026-09-24 07:48:33.567925','Payment ID 21 allocated to Remittance ID 8. Remittance Status: Underpaid','2026-09-24 07:48:33.567924',NULL),(34,'MpesaC2BAllocated','MpesaTransaction','10',NULL,'Allocated','MpesaIntegration','2026-09-24 07:48:33.587422','M-PESA payment of KES 3,000.00 (Ref: SIMPLQAFBN) automatically allocated to KCB 456B (Driver: John Kamau) for 2026-09-24.','2026-09-24 07:48:33.587422',NULL),(35,'PaymentAllocated','PaymentAllocation','2',NULL,'Allocated KES 3,000.00 to KCB 456B for 2026-09-24','Owner','2026-09-24 07:48:33.815145','Payment ID 22 allocated to Remittance ID 8. Remittance Status: Underpaid','2026-09-24 07:48:33.815145',NULL),(36,'MpesaC2BAllocated','MpesaTransaction','10',NULL,'Allocated','MpesaIntegration','2026-09-24 07:48:33.826627','M-PESA payment of KES 3,000.00 (Ref: SIMPLQAFBN) automatically allocated to KCB 456B (Driver: John Kamau) for 2026-09-24.','2026-09-24 07:48:33.826626',NULL),(37,'PaymentAllocated','PaymentAllocation','3',NULL,'Allocated KES 2,200.00 to KDA 123A for 2026-09-24','Owner','2026-09-24 07:50:39.292205','Payment ID 23 allocated to Remittance ID 9. Remittance Status: Underpaid','2026-09-24 07:50:39.292204',NULL),(38,'MpesaManualReviewResolved','MpesaTransaction','11','NeedsReview','Allocated','Admin Owner','2026-09-24 07:50:39.407041','Manually resolved M-PESA SIMHAEXPL5 (KES 2,200.00) to KDA 123A and driver Peter Mwangi.','2026-09-24 07:50:39.407040',NULL),(39,'BackupCreated','Backup','startup_backup_20260924_081724.flb',NULL,'9.9 KB','ServerScheduledJob','2026-09-24 08:17:25.277934','Database backup created successfully (9.9 KB, Encrypted: False).','2026-09-24 08:17:25.277727',NULL),(40,'BackupCreated','Backup','startup_backup_20260924_084031.flb',NULL,'9.9 KB','ServerScheduledJob','2026-09-24 08:40:32.272670','Database backup created successfully (9.9 KB, Encrypted: False).','2026-09-24 08:40:32.272233',NULL),(41,'BackupCreated','Backup','startup_backup_20260924_124605.flb',NULL,'9.9 KB','ServerScheduledJob','2026-09-24 12:46:06.101319','Database backup created successfully (9.9 KB, Encrypted: False).','2026-09-24 12:46:06.101131',NULL),(42,'BackupCreated','Backup','startup_backup_20260924_140113.flb',NULL,'10.0 KB','ServerScheduledJob','2026-09-24 14:01:14.278234','Database backup created successfully (10.0 KB, Encrypted: False).','2026-09-24 14:01:14.278010',NULL),(43,'BackupCreated','Backup','startup_backup_20260925_061007.flb',NULL,'10.0 KB','ServerScheduledJob','2026-09-25 06:10:07.544042','Database backup created successfully (10.0 KB, Encrypted: False).','2026-09-25 06:10:07.543853',NULL),(44,'BackupCreated','Backup','startup_backup_20260925_061038.flb',NULL,'10.0 KB','ServerScheduledJob','2026-09-25 06:10:38.973461','Database backup created successfully (10.0 KB, Encrypted: False).','2026-09-25 06:10:38.973258',NULL),(45,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-09-25 06:25:41.891250','Invalid password entered for \'admin\'.','2026-09-25 06:25:41.891250',NULL),(46,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-25 06:29:47.495617','Owner \'admin\' logged in successfully.','2026-09-25 06:29:47.495616',NULL),(47,'BackupCreated','Backup','startup_backup_20260925_072907.flb',NULL,'10.2 KB','ServerScheduledJob','2026-09-25 07:29:07.604506','Database backup created successfully (10.2 KB, Encrypted: False).','2026-09-25 07:29:07.604308',NULL),(48,'BackupCreated','Backup','startup_backup_20260925_082016.flb',NULL,'10.2 KB','ServerScheduledJob','2026-09-25 08:20:16.917933','Database backup created successfully (10.2 KB, Encrypted: False).','2026-09-25 08:20:16.917711',NULL),(49,'FailedLoginAttempt','Owner',NULL,NULL,NULL,'System','2026-09-25 08:22:42.587795','Failed login for unknown username \'test\'.','2026-09-25 08:22:42.587795',NULL),(50,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-09-25 08:29:01.093069','Invalid password entered for \'admin\'.','2026-09-25 08:29:01.093069',NULL),(51,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-25 08:30:50.325413','Owner \'admin\' logged in successfully.','2026-09-25 08:30:50.325413',NULL),(52,'BackupCreated','Backup','startup_backup_20260925_083710.flb',NULL,'10.3 KB','ServerScheduledJob','2026-09-25 08:37:10.452120','Database backup created successfully (10.3 KB, Encrypted: False).','2026-09-25 08:37:10.451782',NULL),(53,'BackupCreated','Backup','startup_backup_20260925_092806.flb',NULL,'10.4 KB','ServerScheduledJob','2026-09-25 09:28:07.217908','Database backup created successfully (10.4 KB, Encrypted: False).','2026-09-25 09:28:07.217711',NULL),(54,'BackupCreated','Backup','startup_backup_20260925_095513.flb',NULL,'10.4 KB','ServerScheduledJob','2026-09-25 09:55:13.476728','Database backup created successfully (10.4 KB, Encrypted: False).','2026-09-25 09:55:13.476542',NULL),(55,'BackupCreated','Backup','startup_backup_20260925_100639.flb',NULL,'10.4 KB','ServerScheduledJob','2026-09-25 10:06:40.033929','Database backup created successfully (10.4 KB, Encrypted: False).','2026-09-25 10:06:40.033736',NULL),(56,'BackupCreated','Backup','startup_backup_20260928_054903.flb',NULL,'10.5 KB','ServerScheduledJob','2026-09-28 05:49:04.146369','Database backup created successfully (10.5 KB, Encrypted: False).','2026-09-28 05:49:04.146172',NULL),(57,'BackupCreated','Backup','startup_backup_20260928_062456.flb',NULL,'10.5 KB','ServerScheduledJob','2026-09-28 06:24:56.512338','Database backup created successfully (10.5 KB, Encrypted: False).','2026-09-28 06:24:56.512136',NULL),(58,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-28 06:37:11.766081','Owner \'admin\' logged in successfully.','2026-09-28 06:37:11.766081',NULL),(59,'BackupCreated','Backup','startup_backup_20260928_065443.flb',NULL,'10.5 KB','ServerScheduledJob','2026-09-28 06:54:44.055503','Database backup created successfully (10.5 KB, Encrypted: False).','2026-09-28 06:54:44.055291',NULL),(60,'BackupPruned','Backup','startup_backup_20260923_063141.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_063141.flb',NULL,'System','2026-09-28 06:54:44.361035','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 06:54:44.361034',NULL),(61,'BackupCreated','Backup','startup_backup_20260928_070541.flb',NULL,'10.7 KB','ServerScheduledJob','2026-09-28 07:05:41.411737','Database backup created successfully (10.7 KB, Encrypted: False).','2026-09-28 07:05:41.411533',NULL),(62,'BackupPruned','Backup','startup_backup_20260923_070739.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_070739.flb',NULL,'System','2026-09-28 07:05:41.645055','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 07:05:41.645054',NULL),(63,'BackupCreated','Backup','startup_backup_20260928_075429.flb',NULL,'10.7 KB','ServerScheduledJob','2026-09-28 07:54:29.614051','Database backup created successfully (10.7 KB, Encrypted: False).','2026-09-28 07:54:29.613843',NULL),(64,'BackupPruned','Backup','startup_backup_20260923_095611.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_095611.flb',NULL,'System','2026-09-28 07:54:29.924898','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 07:54:29.924898',NULL),(65,'BackupCreated','Backup','startup_backup_20260928_080208.flb',NULL,'10.8 KB','ServerScheduledJob','2026-09-28 08:02:09.318920','Database backup created successfully (10.8 KB, Encrypted: False).','2026-09-28 08:02:09.318701',NULL),(66,'BackupPruned','Backup','startup_backup_20260923_101601.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_101601.flb',NULL,'System','2026-09-28 08:02:09.580434','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 08:02:09.580434',NULL),(67,'BackupCreated','Backup','startup_backup_20260928_083822.flb',NULL,'10.9 KB','ServerScheduledJob','2026-09-28 08:38:23.260185','Database backup created successfully (10.9 KB, Encrypted: False).','2026-09-28 08:38:23.259836',NULL),(68,'BackupPruned','Backup','startup_backup_20260923_112549.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_112549.flb',NULL,'System','2026-09-28 08:38:23.766485','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 08:38:23.766484',NULL),(69,'BackupCreated','Backup','startup_backup_20260928_083858.flb',NULL,'11.0 KB','ServerScheduledJob','2026-09-28 08:38:58.856103','Database backup created successfully (11.0 KB, Encrypted: False).','2026-09-28 08:38:58.855765',NULL),(70,'BackupPruned','Backup','startup_backup_20260923_113822.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_113822.flb',NULL,'System','2026-09-28 08:38:59.133927','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 08:38:59.133927',NULL),(71,'BackupCreated','Backup','startup_backup_20260928_084447.flb',NULL,'11.0 KB','ServerScheduledJob','2026-09-28 08:44:47.423271','Database backup created successfully (11.0 KB, Encrypted: False).','2026-09-28 08:44:47.423012',NULL),(72,'BackupPruned','Backup','startup_backup_20260923_114209.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_114209.flb',NULL,'System','2026-09-28 08:44:47.696211','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 08:44:47.696211',NULL),(73,'BackupCreated','Backup','startup_backup_20260928_085100.flb',NULL,'11.1 KB','ServerScheduledJob','2026-09-28 08:51:00.652716','Database backup created successfully (11.1 KB, Encrypted: False).','2026-09-28 08:51:00.652430',NULL),(74,'BackupPruned','Backup','startup_backup_20260923_115101.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_115101.flb',NULL,'System','2026-09-28 08:51:00.926940','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 08:51:00.926939',NULL),(75,'BackupCreated','Backup','startup_backup_20260928_085342.flb',NULL,'11.1 KB','ServerScheduledJob','2026-09-28 08:53:42.454849','Database backup created successfully (11.1 KB, Encrypted: False).','2026-09-28 08:53:42.454595',NULL),(76,'BackupPruned','Backup','startup_backup_20260923_115308.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_115308.flb',NULL,'System','2026-09-28 08:53:42.790244','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 08:53:42.790244',NULL),(77,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-28 08:54:48.376750','Owner \'admin\' logged in successfully.','2026-09-28 08:54:48.376749',NULL),(78,'BackupCreated','Backup','startup_backup_20260928_090259.flb',NULL,'11.3 KB','ServerScheduledJob','2026-09-28 09:02:59.961684','Database backup created successfully (11.3 KB, Encrypted: False).','2026-09-28 09:02:59.961359',NULL),(79,'BackupPruned','Backup','startup_backup_20260923_115440.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_115440.flb',NULL,'System','2026-09-28 09:03:00.583784','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 09:03:00.583783',NULL),(80,'RoleUpdated','Owner','1','','Admin','admin','2026-09-28 09:25:00.164675','Role updated for \'admin\'.','2026-09-28 09:25:00.164674',NULL),(81,'BackupCreated','Backup','startup_backup_20260928_110744.flb',NULL,'11.4 KB','ServerScheduledJob','2026-09-28 11:07:45.013067','Database backup created successfully (11.4 KB, Encrypted: False).','2026-09-28 11:07:45.012878',NULL),(82,'BackupPruned','Backup','startup_backup_20260923_115754.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_115754.flb',NULL,'System','2026-09-28 11:07:45.261730','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 11:07:45.261729',NULL),(83,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-09-28 11:20:52.181819','Invalid password entered for \'admin\'.','2026-09-28 11:20:52.181818',NULL),(84,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-28 11:21:00.588062','Owner \'admin\' logged in successfully.','2026-09-28 11:21:00.588062',NULL),(85,'BackupCreated','Backup','startup_backup_20260928_113515.flb',NULL,'11.5 KB','ServerScheduledJob','2026-09-28 11:35:15.861909','Database backup created successfully (11.5 KB, Encrypted: False).','2026-09-28 11:35:15.861659',NULL),(86,'BackupPruned','Backup','startup_backup_20260923_131442.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_131442.flb',NULL,'System','2026-09-28 11:35:16.160303','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-28 11:35:16.160302',NULL),(87,'BackupCreated','Backup','startup_backup_20260929_062653.flb',NULL,'11.6 KB','ServerScheduledJob','2026-09-29 06:26:53.327373','Database backup created successfully (11.6 KB, Encrypted: False).','2026-09-29 06:26:53.327129',NULL),(88,'BackupPruned','Backup','startup_backup_20260923_135252.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260923_135252.flb',NULL,'System','2026-09-29 06:26:53.749409','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 06:26:53.749408',NULL),(89,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-09-29 06:31:32.141058','Invalid password entered for \'admin\'.','2026-09-29 06:31:32.141057',NULL),(90,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-29 06:31:47.513218','Owner \'admin\' logged in successfully.','2026-09-29 06:31:47.513217',NULL),(91,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-09-29 06:44:33.627392','Invalid password entered for \'admin\'.','2026-09-29 06:44:33.627392',NULL),(92,'BackupCreated','Backup','startup_backup_20260929_065538.flb',NULL,'11.8 KB','ServerScheduledJob','2026-09-29 06:55:38.997849','Database backup created successfully (11.8 KB, Encrypted: False).','2026-09-29 06:55:38.997305',NULL),(93,'BackupPruned','Backup','startup_backup_20260924_064433.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260924_064433.flb',NULL,'System','2026-09-29 06:55:39.527459','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 06:55:39.527458',NULL),(94,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-29 06:56:28.100733','Owner \'admin\' logged in successfully.','2026-09-29 06:56:28.100732',NULL),(95,'BackupCreated','Backup','startup_backup_20260929_070141.flb',NULL,'11.9 KB','ServerScheduledJob','2026-09-29 07:01:42.185845','Database backup created successfully (11.9 KB, Encrypted: False).','2026-09-29 07:01:42.185647',NULL),(96,'BackupPruned','Backup','fleetledger_backup_20260924_070540.flb','C:\\ProgramData\\FleetLedger\\Backups\\fleetledger_backup_20260924_070540.flb',NULL,'System','2026-09-29 07:01:42.446382','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 07:01:42.446381',NULL),(97,'BackupCreated','Backup','startup_backup_20260929_070742.flb',NULL,'12.0 KB','ServerScheduledJob','2026-09-29 07:07:43.238103','Database backup created successfully (12.0 KB, Encrypted: False).','2026-09-29 07:07:43.237885',NULL),(98,'BackupPruned','Backup','startup_backup_20260924_074441.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260924_074441.flb',NULL,'System','2026-09-29 07:07:43.523869','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 07:07:43.523868',NULL),(99,'BackupCreated','Backup','startup_backup_20260929_075959.flb',NULL,'12.0 KB','ServerScheduledJob','2026-09-29 07:59:59.327118','Database backup created successfully (12.0 KB, Encrypted: False).','2026-09-29 07:59:59.326928',NULL),(100,'BackupPruned','Backup','startup_backup_20260924_081724.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260924_081724.flb',NULL,'System','2026-09-29 07:59:59.628437','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 07:59:59.628437',NULL),(101,'BackupCreated','Backup','startup_backup_20260929_081723.flb',NULL,'12.1 KB','ServerScheduledJob','2026-09-29 08:17:24.001076','Database backup created successfully (12.1 KB, Encrypted: False).','2026-09-29 08:17:24.000880',NULL),(102,'BackupPruned','Backup','startup_backup_20260924_084031.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260924_084031.flb',NULL,'System','2026-09-29 08:17:24.310703','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 08:17:24.310702',NULL),(103,'BackupCreated','Backup','startup_backup_20260929_093034.flb',NULL,'12.2 KB','ServerScheduledJob','2026-09-29 09:30:34.326952','Database backup created successfully (12.2 KB, Encrypted: False).','2026-09-29 09:30:34.326757',NULL),(104,'BackupPruned','Backup','startup_backup_20260924_124605.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260924_124605.flb',NULL,'System','2026-09-29 09:30:34.605403','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 09:30:34.605403',NULL),(105,'BackupCreated','Backup','startup_backup_20260929_093217.flb',NULL,'12.3 KB','ServerScheduledJob','2026-09-29 09:32:18.019267','Database backup created successfully (12.3 KB, Encrypted: False).','2026-09-29 09:32:18.019070',NULL),(106,'BackupPruned','Backup','startup_backup_20260924_140113.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260924_140113.flb',NULL,'System','2026-09-29 09:32:18.255430','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 09:32:18.255429',NULL),(107,'CreateDriver','Driver','4',NULL,'Samuel Waweru (ID: 31223344)','Owner','2026-09-29 09:35:15.982556','Added driver Samuel Waweru','2026-09-29 09:35:15.982555',NULL),(108,'RemoveDriverAlias','DriverPaymentName','9','SAMUEL WAWERU',NULL,'Owner','2026-09-29 09:35:32.303472','Removed alias \'SAMUEL WAWERU\' for driver ID 4','2026-09-29 09:35:32.303471',NULL),(109,'DriverHardDeleted','Driver','4','Samuel Waweru',NULL,'Owner','2026-09-29 09:35:32.335365','Driver \'Samuel Waweru\' was permanently deleted as they had no operational history.','2026-09-29 09:35:32.335364',NULL),(110,'BackupCreated','Backup','startup_backup_20260929_093905.flb',NULL,'12.5 KB','ServerScheduledJob','2026-09-29 09:39:06.013446','Database backup created successfully (12.5 KB, Encrypted: False).','2026-09-29 09:39:06.013260',NULL),(111,'BackupPruned','Backup','startup_backup_20260925_061007.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260925_061007.flb',NULL,'System','2026-09-29 09:39:06.276236','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 09:39:06.276236',NULL),(112,'BackupCreated','Backup','startup_backup_20260929_094757.flb',NULL,'12.6 KB','ServerScheduledJob','2026-09-29 09:47:57.905267','Database backup created successfully (12.6 KB, Encrypted: False).','2026-09-29 09:47:57.904773',NULL),(113,'BackupPruned','Backup','startup_backup_20260925_061038.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260925_061038.flb',NULL,'System','2026-09-29 09:47:58.286493','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 09:47:58.286492',NULL),(114,'BackupCreated','Backup','startup_backup_20260929_101327.flb',NULL,'12.6 KB','ServerScheduledJob','2026-09-29 10:13:28.095738','Database backup created successfully (12.6 KB, Encrypted: False).','2026-09-29 10:13:28.095404',NULL),(115,'BackupPruned','Backup','startup_backup_20260925_072907.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260925_072907.flb',NULL,'System','2026-09-29 10:13:28.807675','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 10:13:28.807675',NULL),(116,'BackupCreated','Backup','startup_backup_20260929_101606.flb',NULL,'12.7 KB','ServerScheduledJob','2026-09-29 10:16:07.270628','Database backup created successfully (12.7 KB, Encrypted: False).','2026-09-29 10:16:07.270299',NULL),(117,'BackupPruned','Backup','startup_backup_20260925_082016.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260925_082016.flb',NULL,'System','2026-09-29 10:16:07.547712','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 10:16:07.547712',NULL),(118,'BackupCreated','Backup','startup_backup_20260929_102207.flb',NULL,'12.8 KB','ServerScheduledJob','2026-09-29 10:22:07.783059','Database backup created successfully (12.8 KB, Encrypted: False).','2026-09-29 10:22:07.782841',NULL),(119,'BackupPruned','Backup','startup_backup_20260925_083710.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260925_083710.flb',NULL,'System','2026-09-29 10:22:08.047847','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 10:22:08.047847',NULL),(120,'BackupCreated','Backup','startup_backup_20260929_102447.flb',NULL,'12.8 KB','ServerScheduledJob','2026-09-29 10:24:47.854209','Database backup created successfully (12.8 KB, Encrypted: False).','2026-09-29 10:24:47.854009',NULL),(121,'BackupPruned','Backup','startup_backup_20260925_092806.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260925_092806.flb',NULL,'System','2026-09-29 10:24:48.100815','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 10:24:48.100815',NULL),(122,'BackupCreated','Backup','startup_backup_20260929_102813.flb',NULL,'12.9 KB','ServerScheduledJob','2026-09-29 10:28:14.228781','Database backup created successfully (12.9 KB, Encrypted: False).','2026-09-29 10:28:14.228591',NULL),(123,'BackupPruned','Backup','startup_backup_20260925_095513.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260925_095513.flb',NULL,'System','2026-09-29 10:28:14.478682','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 10:28:14.478681',NULL),(124,'CreateDriver','Driver','5',NULL,'Lorna Njoki (ID: 2356478)','Owner','2026-09-29 11:47:58.387917','Added driver Lorna Njoki','2026-09-29 11:47:58.387917',NULL),(125,'BackupCreated','Backup','startup_backup_20260929_115531.flb',NULL,'13.1 KB','ServerScheduledJob','2026-09-29 11:55:31.329359','Database backup created successfully (13.1 KB, Encrypted: False).','2026-09-29 11:55:31.329137',NULL),(126,'BackupPruned','Backup','startup_backup_20260925_100639.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260925_100639.flb',NULL,'System','2026-09-29 11:55:31.606177','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 11:55:31.606176',NULL),(127,'BackupCreated','Backup','startup_backup_20260929_120634.flb',NULL,'13.3 KB','ServerScheduledJob','2026-09-29 12:06:34.444063','Database backup created successfully (13.3 KB, Encrypted: False).','2026-09-29 12:06:34.443868',NULL),(128,'BackupPruned','Backup','startup_backup_20260928_054903.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_054903.flb',NULL,'System','2026-09-29 12:06:34.734943','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 12:06:34.734943',NULL),(129,'ChangeDriverStatus','Driver','5','Active','Inactive','Owner','2026-09-29 13:02:36.010261','Driver status changed from Active to Inactive effective 2026-09-29. User: Owner. Reason: didnt meet startands','2026-09-29 13:02:36.010261',NULL),(130,'ChangeDriverStatus','Driver','5','Inactive','Active','Owner','2026-09-29 13:03:51.978670','Driver status changed from Inactive to Active effective 2026-09-29. User: Owner. Reason: newly assigned','2026-09-29 13:03:51.978669',NULL),(131,'BackupCreated','Backup','startup_backup_20260929_131921.flb',NULL,'13.6 KB','ServerScheduledJob','2026-09-29 13:19:21.767318','Database backup created successfully (13.6 KB, Encrypted: False).','2026-09-29 13:19:21.767127',NULL),(132,'BackupPruned','Backup','startup_backup_20260928_062456.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_062456.flb',NULL,'System','2026-09-29 13:19:22.049703','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 13:19:22.049702',NULL),(133,'BackupCreated','Backup','startup_backup_20260929_134803.flb',NULL,'13.7 KB','ServerScheduledJob','2026-09-29 13:48:03.662317','Database backup created successfully (13.7 KB, Encrypted: False).','2026-09-29 13:48:03.661955',NULL),(134,'BackupPruned','Backup','startup_backup_20260928_065443.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_065443.flb',NULL,'System','2026-09-29 13:48:04.034628','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 13:48:04.034628',NULL),(135,'BackupCreated','Backup','startup_backup_20260929_135224.flb',NULL,'13.8 KB','ServerScheduledJob','2026-09-29 13:52:25.196959','Database backup created successfully (13.8 KB, Encrypted: False).','2026-09-29 13:52:25.196647',NULL),(136,'BackupPruned','Backup','startup_backup_20260928_070541.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_070541.flb',NULL,'System','2026-09-29 13:52:25.630200','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-29 13:52:25.630200',NULL),(137,'BackupCreated','Backup','startup_backup_20260930_053318.flb',NULL,'13.9 KB','ServerScheduledJob','2026-09-30 05:33:18.516941','Database backup created successfully (13.9 KB, Encrypted: False).','2026-09-30 05:33:18.516746',NULL),(138,'BackupPruned','Backup','startup_backup_20260928_075429.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_075429.flb',NULL,'System','2026-09-30 05:33:18.821921','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 05:33:18.821921',NULL),(139,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-09-30 05:34:58.895766','Owner \'admin\' logged in successfully.','2026-09-30 05:34:58.895766',NULL),(140,'BackupCreated','Backup','startup_backup_20260930_055319.flb',NULL,'14.0 KB','ServerScheduledJob','2026-09-30 05:53:20.167660','Database backup created successfully (14.0 KB, Encrypted: False).','2026-09-30 05:53:20.167464',NULL),(141,'BackupPruned','Backup','startup_backup_20260928_080208.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_080208.flb',NULL,'System','2026-09-30 05:53:20.421338','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 05:53:20.421337',NULL),(142,'UpdateVehicle','Vehicle','2',NULL,'KCB 456B updated','Owner','2026-09-30 06:05:09.428423','Updated details for vehicle KCB 456B','2026-09-30 06:05:09.428423',NULL),(143,'ChangeVehicleStatus','Vehicle','2','Active','Active','Owner','2026-09-30 06:05:32.275676','Status changed from Active to Active effective 2026-09-30. Changed By: Fleet Owner. Reason: Status updated via web dashboard','2026-09-30 06:05:32.275676',NULL),(144,'BackupCreated','Backup','startup_backup_20260930_060834.flb',NULL,'14.1 KB','ServerScheduledJob','2026-09-30 06:08:35.155454','Database backup created successfully (14.1 KB, Encrypted: False).','2026-09-30 06:08:35.155259',NULL),(145,'BackupPruned','Backup','startup_backup_20260928_083822.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_083822.flb',NULL,'System','2026-09-30 06:08:35.444775','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 06:08:35.444775',NULL),(146,'UpdateVehicle','Vehicle','2',NULL,'KCB 456B updated','Owner','2026-09-30 06:08:42.446075','Updated details for vehicle KCB 456B','2026-09-30 06:08:42.446075',NULL),(147,'UpdateVehicle','Vehicle','2',NULL,'KCB 456B updated','Owner','2026-09-30 06:08:53.591836','Updated details for vehicle KCB 456B','2026-09-30 06:08:53.591835',NULL),(148,'UpdateVehicle','Vehicle','2',NULL,'KCB 456B updated','Owner','2026-09-30 06:15:38.962577','Updated details for vehicle KCB 456B','2026-09-30 06:15:38.962577',NULL),(149,'ChangeVehicleStatus','Vehicle','2','Active','Active','Owner','2026-09-30 06:15:39.027340','Status changed from Active to Active effective 2026-09-30. Changed By: Fleet Owner. Reason: Status updated via web dashboard','2026-09-30 06:15:39.027339',NULL),(150,'BackupCreated','Backup','startup_backup_20260930_062534.flb',NULL,'14.3 KB','ServerScheduledJob','2026-09-30 06:25:35.070733','Database backup created successfully (14.3 KB, Encrypted: False).','2026-09-30 06:25:35.070541',NULL),(151,'BackupPruned','Backup','startup_backup_20260928_083858.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_083858.flb',NULL,'System','2026-09-30 06:25:35.323746','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 06:25:35.323745',NULL),(152,'DriverAssigned','DriverVehicleAssignment','6',NULL,'Driver: Lorna Njoki (5) -> Vehicle: KCB 456B (2)','Owner','2026-09-30 06:27:42.744863','Assigned Lorna Njoki to KCB 456B from 2026-09-30 (Target: 7,500.00)','2026-09-30 06:27:42.744863',NULL),(153,'BackupCreated','Backup','startup_backup_20260930_070327.flb',NULL,'14.4 KB','ServerScheduledJob','2026-09-30 07:03:27.978037','Database backup created successfully (14.4 KB, Encrypted: False).','2026-09-30 07:03:27.977844',NULL),(154,'BackupPruned','Backup','startup_backup_20260928_084447.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_084447.flb',NULL,'System','2026-09-30 07:03:28.327867','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 07:03:28.327867',NULL),(155,'BackupCreated','Backup','startup_backup_20260930_071135.flb',NULL,'14.5 KB','ServerScheduledJob','2026-09-30 07:11:36.218947','Database backup created successfully (14.5 KB, Encrypted: False).','2026-09-30 07:11:36.218589',NULL),(156,'BackupPruned','Backup','startup_backup_20260928_085100.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_085100.flb',NULL,'System','2026-09-30 07:11:36.448181','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 07:11:36.448181',NULL),(157,'BackupCreated','Backup','startup_backup_20260930_072241.flb',NULL,'14.6 KB','ServerScheduledJob','2026-09-30 07:22:42.227707','Database backup created successfully (14.6 KB, Encrypted: False).','2026-09-30 07:22:42.227502',NULL),(158,'BackupPruned','Backup','startup_backup_20260928_085342.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_085342.flb',NULL,'System','2026-09-30 07:22:42.525969','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 07:22:42.525968',NULL),(159,'BackupCreated','Backup','startup_backup_20260930_072817.flb',NULL,'14.6 KB','ServerScheduledJob','2026-09-30 07:28:17.751599','Database backup created successfully (14.6 KB, Encrypted: False).','2026-09-30 07:28:17.751404',NULL),(160,'BackupPruned','Backup','startup_backup_20260928_090259.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_090259.flb',NULL,'System','2026-09-30 07:28:18.040715','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 07:28:18.040715',NULL),(161,'BackupCreated','Backup','startup_backup_20260930_073514.flb',NULL,'14.7 KB','ServerScheduledJob','2026-09-30 07:35:15.237481','Database backup created successfully (14.7 KB, Encrypted: False).','2026-09-30 07:35:15.237287',NULL),(162,'BackupPruned','Backup','startup_backup_20260928_110744.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_110744.flb',NULL,'System','2026-09-30 07:35:15.482437','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-09-30 07:35:15.482437',NULL),(163,'BackupCreated','Backup','startup_backup_20261001_053932.flb',NULL,'14.8 KB','ServerScheduledJob','2026-10-01 05:39:32.549376','Database backup created successfully (14.8 KB, Encrypted: False).','2026-10-01 05:39:32.549167',NULL),(164,'BackupPruned','Backup','startup_backup_20260928_113515.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260928_113515.flb',NULL,'System','2026-10-01 05:39:32.809038','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-01 05:39:32.809038',NULL),(165,'BackupCreated','Backup','startup_backup_20261001_061204.flb',NULL,'14.8 KB','ServerScheduledJob','2026-10-01 06:12:04.774340','Database backup created successfully (14.8 KB, Encrypted: False).','2026-10-01 06:12:04.774144',NULL),(166,'BackupPruned','Backup','startup_backup_20260929_062653.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_062653.flb',NULL,'System','2026-10-01 06:12:05.042876','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-01 06:12:05.042875',NULL),(167,'UpdateVehicle','Vehicle','2',NULL,'KCB 456B updated','Owner','2026-10-01 07:05:51.421627','Updated details for vehicle KCB 456B','2026-10-01 07:05:51.421626',NULL),(168,'ChangeVehicleStatus','Vehicle','2','Active','Active','Owner','2026-10-01 07:05:51.488781','Status changed from Active to Active effective 2026-10-01. Changed By: Fleet Owner. Reason: Status updated via web dashboard','2026-10-01 07:05:51.488780',NULL),(169,'BackupCreated','Backup','startup_backup_20261001_072032.flb',NULL,'14.9 KB','ServerScheduledJob','2026-10-01 07:20:32.416025','Database backup created successfully (14.9 KB, Encrypted: False).','2026-10-01 07:20:32.415631',NULL),(170,'BackupPruned','Backup','startup_backup_20260929_065538.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_065538.flb',NULL,'System','2026-10-01 07:20:32.674424','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-01 07:20:32.674424',NULL),(171,'BackupCreated','Backup','startup_backup_20261001_080333.flb',NULL,'15.0 KB','ServerScheduledJob','2026-10-01 08:03:34.129244','Database backup created successfully (15.0 KB, Encrypted: False).','2026-10-01 08:03:34.128995',NULL),(172,'BackupPruned','Backup','startup_backup_20260929_070141.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_070141.flb',NULL,'System','2026-10-01 08:03:34.412514','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-01 08:03:34.412514',NULL),(173,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-01 08:05:31.787141','Invalid password entered for \'admin\'.','2026-10-01 08:05:31.787141',NULL),(174,'BackupCreated','Backup','startup_backup_20261002_053937.flb',NULL,'15.1 KB','ServerScheduledJob','2026-10-02 05:39:37.652154','Database backup created successfully (15.1 KB, Encrypted: False).','2026-10-02 05:39:37.652153',NULL),(175,'BackupPruned','Backup','startup_backup_20260929_070742.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_070742.flb',NULL,'System','2026-10-02 05:39:37.731286','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-02 05:39:37.731285',NULL),(176,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-02 05:54:43.547158','Owner \'admin\' logged in successfully.','2026-10-02 05:54:43.547157',NULL),(177,'BackupCreated','Backup','startup_backup_20261002_060430.flb',NULL,'15.2 KB','ServerScheduledJob','2026-10-02 06:04:30.922323','Database backup created successfully (15.2 KB, Encrypted: False).','2026-10-02 06:04:30.921899',NULL),(178,'BackupPruned','Backup','startup_backup_20260929_075959.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_075959.flb',NULL,'System','2026-10-02 06:04:31.423971','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-02 06:04:31.423970',NULL),(179,'BackupCreated','Backup','startup_backup_20261002_063027.flb',NULL,'15.2 KB','ServerScheduledJob','2026-10-02 06:30:27.873706','Database backup created successfully (15.2 KB, Encrypted: False).','2026-10-02 06:30:27.873510',NULL),(180,'BackupPruned','Backup','startup_backup_20260929_081723.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_081723.flb',NULL,'System','2026-10-02 06:30:28.213331','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-02 06:30:28.213331',NULL),(181,'BackupCreated','Backup','startup_backup_20261002_100512.flb',NULL,'15.3 KB','ServerScheduledJob','2026-10-02 10:05:12.785587','Database backup created successfully (15.3 KB, Encrypted: False).','2026-10-02 10:05:12.784999',NULL),(182,'BackupPruned','Backup','startup_backup_20260929_093034.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_093034.flb',NULL,'System','2026-10-02 10:05:13.140480','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-02 10:05:13.140479',NULL),(183,'BackupCreated','Backup','startup_backup_20261005_055439.flb',NULL,'15.4 KB','ServerScheduledJob','2026-10-05 05:54:39.726259','Database backup created successfully (15.4 KB, Encrypted: False).','2026-10-05 05:54:39.726071',NULL),(184,'BackupPruned','Backup','startup_backup_20260929_093217.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_093217.flb',NULL,'System','2026-10-05 05:54:40.008558','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-05 05:54:40.008558',NULL),(185,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-05 05:55:14.879618','Invalid password entered for \'admin\'.','2026-10-05 05:55:14.879617',NULL),(186,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-05 05:55:39.617287','Invalid password entered for \'admin\'.','2026-10-05 05:55:39.617286',NULL),(187,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-05 05:56:44.890409','Owner \'admin\' logged in successfully.','2026-10-05 05:56:44.890409',NULL),(188,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-05 05:58:58.733665','Owner \'admin\' logged in successfully.','2026-10-05 05:58:58.733664',NULL),(189,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-05 06:07:07.647780','Owner \'admin\' logged in successfully.','2026-10-05 06:07:07.647779',NULL),(190,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-05 12:55:37.052961','Owner \'admin\' logged in successfully.','2026-10-05 12:55:37.052960',NULL),(191,'BackupCreated','Backup','startup_backup_20261006_064729.flb',NULL,'15.6 KB','ServerScheduledJob','2026-10-06 06:47:29.802395','Database backup created successfully (15.6 KB, Encrypted: False).','2026-10-06 06:47:29.802207',NULL),(192,'BackupPruned','Backup','startup_backup_20260929_093905.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_093905.flb',NULL,'System','2026-10-06 06:47:30.084887','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 06:47:30.084886',NULL),(193,'DriverAssignmentUpdated','DriverVehicleAssignment','6','Dates: 2026-09-30 to Present, Target: 7,500.00','Dates: 2026-09-30 to Present, Target: 7,500.00, Status: Ended','Owner','2026-10-06 07:53:39.924227','Assignment #6 updated for Lorna Njoki on KCB 456B.','2026-10-06 07:53:39.924226',NULL),(194,'ChangeVehicleStatus','Vehicle','2','Active','Active','Owner','2026-10-06 08:04:19.597561','Status changed from Active to Active effective 2026-10-06. Changed By: Owner. Reason: Decommissioned by fleet owner','2026-10-06 08:04:19.597560',NULL),(195,'BackupCreated','Backup','startup_backup_20261006_080517.flb',NULL,'15.8 KB','ServerScheduledJob','2026-10-06 08:05:17.970794','Database backup created successfully (15.8 KB, Encrypted: False).','2026-10-06 08:05:17.970586',NULL),(196,'BackupPruned','Backup','startup_backup_20260929_094757.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_094757.flb',NULL,'System','2026-10-06 08:05:18.603590','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 08:05:18.603589',NULL),(197,'BackupCreated','Backup','startup_backup_20261006_082633.flb',NULL,'15.8 KB','ServerScheduledJob','2026-10-06 08:26:33.776772','Database backup created successfully (15.8 KB, Encrypted: False).','2026-10-06 08:26:33.776581',NULL),(198,'BackupPruned','Backup','startup_backup_20260929_101327.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_101327.flb',NULL,'System','2026-10-06 08:26:34.029190','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 08:26:34.029189',NULL),(199,'BackupCreated','Backup','startup_backup_20261006_083519.flb',NULL,'15.9 KB','ServerScheduledJob','2026-10-06 08:35:19.274255','Database backup created successfully (15.9 KB, Encrypted: False).','2026-10-06 08:35:19.274063',NULL),(200,'BackupPruned','Backup','startup_backup_20260929_101606.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_101606.flb',NULL,'System','2026-10-06 08:35:19.491652','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 08:35:19.491652',NULL),(201,'BackupCreated','Backup','startup_backup_20261006_083935.flb',NULL,'15.9 KB','ServerScheduledJob','2026-10-06 08:39:36.126130','Database backup created successfully (15.9 KB, Encrypted: False).','2026-10-06 08:39:36.125763',NULL),(202,'BackupPruned','Backup','startup_backup_20260929_102207.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_102207.flb',NULL,'System','2026-10-06 08:39:36.390650','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 08:39:36.390650',NULL),(203,'BackupCreated','Backup','startup_backup_20261006_084219.flb',NULL,'16.0 KB','ServerScheduledJob','2026-10-06 08:42:20.017265','Database backup created successfully (16.0 KB, Encrypted: False).','2026-10-06 08:42:20.017052',NULL),(204,'BackupPruned','Backup','startup_backup_20260929_102447.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_102447.flb',NULL,'System','2026-10-06 08:42:20.275546','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 08:42:20.275546',NULL),(205,'DriverAssigned','DriverVehicleAssignment','7',NULL,'Driver: Lorna Njoki (5) -> Vehicle: KCB 456B (2)','Owner','2026-10-06 08:42:48.532296','Assigned Lorna Njoki to KCB 456B from 2026-10-06 (Target: 7,500.00)','2026-10-06 08:42:48.532295',NULL),(206,'BackupCreated','Backup','startup_backup_20261006_085434.flb',NULL,'16.1 KB','ServerScheduledJob','2026-10-06 08:54:34.545683','Database backup created successfully (16.1 KB, Encrypted: False).','2026-10-06 08:54:34.545494',NULL),(207,'BackupPruned','Backup','startup_backup_20260929_102813.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_102813.flb',NULL,'System','2026-10-06 08:54:34.795793','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 08:54:34.795792',NULL),(208,'DriverAssignmentUpdated','DriverVehicleAssignment','7','Dates: 2026-10-06 to Present, Target: 7,500.00','Dates: 2026-10-06 to 2026-10-06, Target: 7,500.00, Status: Ended','Owner','2026-10-06 08:55:01.293517','Assignment #7 updated for Lorna Njoki on KCB 456B.','2026-10-06 08:55:01.293517',NULL),(209,'DriverAssignmentHandoverClosed','DriverVehicleAssignment','2','Driver: John Kamau (Active)','Ended on 2026-10-05 (Status: Ended)','Owner','2026-10-06 08:57:23.782009','Concluded assignment for John Kamau on KCB 456B due to incoming handover to Lorna Njoki on 2026-10-06.','2026-10-06 08:57:23.782009',NULL),(210,'DriverAssigned','DriverVehicleAssignment','8',NULL,'Driver: Lorna Njoki (5) -> Vehicle: KCB 456B (2)','Owner','2026-10-06 08:57:23.822995','Assigned Lorna Njoki to KCB 456B from 2026-10-06 (Target: 7,500.00)','2026-10-06 08:57:23.822994',NULL),(211,'DriverAssignmentUpdated','DriverVehicleAssignment','2','Dates: 2026-07-01 to 2026-10-05, Target: 9,800.00','Dates: 2026-07-01 to Present, Target: 9,800.00, Status: Active','Owner','2026-10-06 09:02:29.671136','Assignment #2 updated for John Kamau on KCB 456B.','2026-10-06 09:02:29.671135',NULL),(212,'BackupCreated','Backup','startup_backup_20261006_091249.flb',NULL,'16.4 KB','ServerScheduledJob','2026-10-06 09:12:50.113809','Database backup created successfully (16.4 KB, Encrypted: False).','2026-10-06 09:12:50.113616',NULL),(213,'BackupPruned','Backup','startup_backup_20260929_115531.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_115531.flb',NULL,'System','2026-10-06 09:12:50.400418','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 09:12:50.400417',NULL),(214,'DriverAssignmentUpdated','DriverVehicleAssignment','2','Dates: 2026-07-01 to Present, Target: 9,800.00','Dates: 2026-07-01 to Present, Target: 9,800.00, Status: Active','Owner','2026-10-06 09:18:33.723943','Assignment #2 updated for John Kamau on KCB 456B.','2026-10-06 09:18:33.723943',NULL),(215,'UpdateVehicle','Vehicle','2',NULL,'KCB 456B updated','Owner','2026-10-06 09:28:05.256197','Updated details for vehicle KCB 456B','2026-10-06 09:28:05.256196',NULL),(216,'BackupCreated','Backup','startup_backup_20261006_094249.flb',NULL,'16.5 KB','ServerScheduledJob','2026-10-06 09:42:49.517317','Database backup created successfully (16.5 KB, Encrypted: False).','2026-10-06 09:42:49.517128',NULL),(217,'BackupPruned','Backup','startup_backup_20260929_120634.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_120634.flb',NULL,'System','2026-10-06 09:42:49.790107','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 09:42:49.790107',NULL),(218,'BackupCreated','Backup','startup_backup_20261006_094844.flb',NULL,'16.6 KB','ServerScheduledJob','2026-10-06 09:48:44.383376','Database backup created successfully (16.6 KB, Encrypted: False).','2026-10-06 09:48:44.383154',NULL),(219,'BackupPruned','Backup','startup_backup_20260929_131921.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_131921.flb',NULL,'System','2026-10-06 09:48:44.632580','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 09:48:44.632579',NULL),(220,'BackupCreated','Backup','startup_backup_20261006_095233.flb',NULL,'16.7 KB','ServerScheduledJob','2026-10-06 09:52:34.088582','Database backup created successfully (16.7 KB, Encrypted: False).','2026-10-06 09:52:34.088383',NULL),(221,'BackupPruned','Backup','startup_backup_20260929_134803.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_134803.flb',NULL,'System','2026-10-06 09:52:34.360465','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 09:52:34.360465',NULL),(222,'BackupCreated','Backup','startup_backup_20261006_100606.flb',NULL,'16.7 KB','ServerScheduledJob','2026-10-06 10:06:06.623424','Database backup created successfully (16.7 KB, Encrypted: False).','2026-10-06 10:06:06.623033',NULL),(223,'BackupPruned','Backup','startup_backup_20260929_135224.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260929_135224.flb',NULL,'System','2026-10-06 10:06:06.935850','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 10:06:06.935849',NULL),(224,'BackupCreated','Backup','startup_backup_20261006_102356.flb',NULL,'16.8 KB','ServerScheduledJob','2026-10-06 10:23:56.387330','Database backup created successfully (16.8 KB, Encrypted: False).','2026-10-06 10:23:56.386989',NULL),(225,'BackupPruned','Backup','startup_backup_20260930_053318.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_053318.flb',NULL,'System','2026-10-06 10:23:56.717491','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 10:23:56.717490',NULL),(226,'BackupCreated','Backup','startup_backup_20261006_103528.flb',NULL,'16.9 KB','ServerScheduledJob','2026-10-06 10:35:28.666177','Database backup created successfully (16.9 KB, Encrypted: False).','2026-10-06 10:35:28.665839',NULL),(227,'BackupPruned','Backup','startup_backup_20260930_055319.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_055319.flb',NULL,'System','2026-10-06 10:35:29.085400','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-06 10:35:29.085399',NULL),(228,'BackupCreated','Backup','startup_backup_20261007_063443.flb',NULL,'16.9 KB','ServerScheduledJob','2026-10-07 06:34:44.236960','Database backup created successfully (16.9 KB, Encrypted: False).','2026-10-07 06:34:44.236761',NULL),(229,'BackupPruned','Backup','startup_backup_20260930_060834.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_060834.flb',NULL,'System','2026-10-07 06:34:44.513597','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-07 06:34:44.513597',NULL),(230,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-07 06:37:52.857082','Invalid password entered for \'admin\'.','2026-10-07 06:37:52.857081',NULL),(231,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 06:49:32.816642','Owner \'admin\' logged in successfully.','2026-10-07 06:49:32.816641',NULL),(232,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 06:49:41.353790','Owner \'admin\' logged in successfully.','2026-10-07 06:49:41.353790',NULL),(233,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 06:50:18.072783','Owner \'admin\' logged in successfully.','2026-10-07 06:50:18.072783',NULL),(234,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 07:08:39.228766','Owner \'admin\' logged in successfully.','2026-10-07 07:08:39.228765',NULL),(235,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 07:10:08.058564','Owner \'admin\' logged in successfully.','2026-10-07 07:10:08.058564',NULL),(236,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 07:17:55.818340','Owner \'admin\' logged in successfully.','2026-10-07 07:17:55.818340',NULL),(237,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 07:20:11.719638','Owner \'admin\' logged in successfully.','2026-10-07 07:20:11.719638',NULL),(238,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 07:22:39.470872','Owner \'admin\' logged in successfully.','2026-10-07 07:22:39.470871',NULL),(239,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 07:25:07.611574','Owner \'admin\' logged in successfully.','2026-10-07 07:25:07.611573',NULL),(240,'BackupCreated','Backup','startup_backup_20261007_075250.flb',NULL,'17.3 KB','ServerScheduledJob','2026-10-07 07:52:50.562106','Database backup created successfully (17.3 KB, Encrypted: False).','2026-10-07 07:52:50.561697',NULL),(241,'BackupPruned','Backup','startup_backup_20260930_062534.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_062534.flb',NULL,'System','2026-10-07 07:52:50.979300','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-07 07:52:50.979299',NULL),(242,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 07:54:17.606493','Owner \'admin\' logged in successfully.','2026-10-07 07:54:17.606492',NULL),(243,'BackupCreated','Backup','startup_backup_20261007_081719.flb',NULL,'17.4 KB','ServerScheduledJob','2026-10-07 08:17:21.156224','Database backup created successfully (17.4 KB, Encrypted: False).','2026-10-07 08:17:21.155708',NULL),(244,'BackupPruned','Backup','startup_backup_20260930_070327.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_070327.flb',NULL,'System','2026-10-07 08:17:22.466497','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-07 08:17:22.466496',NULL),(245,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 08:18:06.095440','Owner \'admin\' logged in successfully.','2026-10-07 08:18:06.095439',NULL),(246,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 08:25:54.144628','Owner \'admin\' logged in successfully.','2026-10-07 08:25:54.144628',NULL),(247,'DriverAssignmentUpdated','DriverVehicleAssignment','2','Dates: 2026-07-01 to Present, Target: 9,800.00','Dates: 2026-07-01 to 2026-10-07, Target: 9,800.00, Status: Ended','Owner','2026-10-07 08:30:01.706294','Assignment #2 updated for John Kamau on KCB 456B.','2026-10-07 08:30:01.706293',NULL),(248,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-07 08:36:29.349933','Owner \'admin\' logged in successfully.','2026-10-07 08:36:29.349932',NULL),(249,'DriverAssigned','DriverVehicleAssignment','9',NULL,'Driver: John Kamau (1) -> Vehicle: KCB 456B (2)','Owner','2026-10-07 08:38:31.826320','Assigned John Kamau to KCB 456B from 2026-10-07 (Target: 7,500.00)','2026-10-07 08:38:31.826319',NULL),(250,'BackupCreated','Backup','startup_backup_20261007_090948.flb',NULL,'17.6 KB','ServerScheduledJob','2026-10-07 09:09:48.477384','Database backup created successfully (17.6 KB, Encrypted: False).','2026-10-07 09:09:48.477186',NULL),(251,'BackupPruned','Backup','startup_backup_20260930_071135.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_071135.flb',NULL,'System','2026-10-07 09:09:48.766613','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-07 09:09:48.766612',NULL),(252,'BackupCreated','Backup','startup_backup_20261007_102901.flb',NULL,'17.7 KB','ServerScheduledJob','2026-10-07 10:29:01.566305','Database backup created successfully (17.7 KB, Encrypted: False).','2026-10-07 10:29:01.565964',NULL),(253,'BackupPruned','Backup','startup_backup_20260930_072241.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_072241.flb',NULL,'System','2026-10-07 10:29:01.934738','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-07 10:29:01.934738',NULL),(254,'BackupCreated','Backup','startup_backup_20261007_103039.flb',NULL,'17.7 KB','ServerScheduledJob','2026-10-07 10:30:39.426823','Database backup created successfully (17.7 KB, Encrypted: False).','2026-10-07 10:30:39.426630',NULL),(255,'BackupPruned','Backup','startup_backup_20260930_072817.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_072817.flb',NULL,'System','2026-10-07 10:30:39.666804','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-07 10:30:39.666803',NULL),(256,'AddVehicleDocument','VehicleDocument','5',NULL,'SaccoPermit (SACCO-2026-TEST)','Owner','2026-10-07 10:30:58.228309','Added SaccoPermit for KDA 123A, expires 2027-04-07','2026-10-07 10:30:58.228308',NULL),(257,'UpdateVehicleDocument','VehicleDocument','5',NULL,'SaccoPermit (SACCO-2026-UPDATED)','Owner','2026-10-07 10:31:05.821226','Updated SaccoPermit for KDA 123A','2026-10-07 10:31:05.821225',NULL),(258,'DeleteVehicleDocument','VehicleDocument','5','SaccoPermit (SACCO-2026-UPDATED)',NULL,'Owner','2026-10-07 10:31:13.385396','Deleted SaccoPermit from KDA 123A','2026-10-07 10:31:13.385396',NULL),(259,'BackupCreated','Backup','startup_backup_20261007_105316.flb',NULL,'17.9 KB','ServerScheduledJob','2026-10-07 10:53:16.902713','Database backup created successfully (17.9 KB, Encrypted: False).','2026-10-07 10:53:16.902500',NULL),(260,'BackupPruned','Backup','startup_backup_20260930_073514.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20260930_073514.flb',NULL,'System','2026-10-07 10:53:17.118167','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-07 10:53:17.118167',NULL),(261,'BackupCreated','Backup','startup_backup_20261008_054209.flb',NULL,'18.0 KB','ServerScheduledJob','2026-10-08 05:42:09.926999','Database backup created successfully (18.0 KB, Encrypted: False).','2026-10-08 05:42:09.926807',NULL),(262,'BackupPruned','Backup','startup_backup_20261001_053932.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261001_053932.flb',NULL,'System','2026-10-08 05:42:10.239630','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-08 05:42:10.239629',NULL),(263,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-08 05:44:57.694893','Invalid password entered for \'admin\'.','2026-10-08 05:44:57.694893',NULL),(264,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-08 05:45:16.457399','Owner \'admin\' logged in successfully.','2026-10-08 05:45:16.457398',NULL),(265,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-08 05:45:20.431715','Invalid password entered for \'admin\'.','2026-10-08 05:45:20.431715',NULL),(266,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-08 05:46:13.706315','Owner \'admin\' logged in successfully.','2026-10-08 05:46:13.706315',NULL),(267,'BackupCreated','Backup','startup_backup_20261008_062235.flb',NULL,'18.2 KB','ServerScheduledJob','2026-10-08 06:22:35.538998','Database backup created successfully (18.2 KB, Encrypted: False).','2026-10-08 06:22:35.538587',NULL),(268,'BackupPruned','Backup','startup_backup_20261001_061204.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261001_061204.flb',NULL,'System','2026-10-08 06:22:35.826797','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-08 06:22:35.826796',NULL),(269,'BackupCreated','Backup','startup_backup_20261008_071705.flb',NULL,'18.2 KB','ServerScheduledJob','2026-10-08 07:17:06.138715','Database backup created successfully (18.2 KB, Encrypted: False).','2026-10-08 07:17:06.138492',NULL),(270,'BackupPruned','Backup','startup_backup_20261001_072032.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261001_072032.flb',NULL,'System','2026-10-08 07:17:06.439793','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-08 07:17:06.439793',NULL),(271,'BackupCreated','Backup','startup_backup_20261008_083412.flb',NULL,'18.3 KB','ServerScheduledJob','2026-10-08 08:34:12.586973','Database backup created successfully (18.3 KB, Encrypted: False).','2026-10-08 08:34:12.586773',NULL),(272,'BackupPruned','Backup','startup_backup_20261001_080333.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261001_080333.flb',NULL,'System','2026-10-08 08:34:12.896276','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-08 08:34:12.896275',NULL),(273,'BackupCreated','Backup','startup_backup_20261008_083904.flb',NULL,'18.3 KB','ServerScheduledJob','2026-10-08 08:39:04.905718','Database backup created successfully (18.3 KB, Encrypted: False).','2026-10-08 08:39:04.905520',NULL),(274,'BackupPruned','Backup','startup_backup_20261002_053937.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261002_053937.flb',NULL,'System','2026-10-08 08:39:05.235113','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-08 08:39:05.235112',NULL),(275,'AddVehicleDocument','VehicleDocument','6',NULL,'Inspection (NTSA-TODAY-01)','Owner','2026-10-08 08:39:42.978284','Added Inspection for KCB 456B, expires 2026-10-08','2026-10-08 08:39:42.978284',NULL),(276,'AddVehicleDocument','VehicleDocument','7',NULL,'SpeedGovernor (SG-2DAYS-02)','Owner','2026-10-08 08:39:43.120834','Added SpeedGovernor for KDA 123A, expires 2026-10-10','2026-10-08 08:39:43.120833',NULL),(277,'AddVehicleDocument','VehicleDocument','8',NULL,'Other (TLB-7DAYS-03)','Owner','2026-10-08 08:39:43.164042','Added Other for KDG 789C, expires 2026-10-14','2026-10-08 08:39:43.164041',NULL),(278,'BackupCreated','Backup','startup_backup_20261008_101409.flb',NULL,'18.7 KB','ServerScheduledJob','2026-10-08 10:14:13.230968','Database backup created successfully (18.7 KB, Encrypted: False).','2026-10-08 10:14:13.229351',NULL),(279,'BackupPruned','Backup','startup_backup_20261002_060430.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261002_060430.flb',NULL,'System','2026-10-08 10:14:14.503430','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-08 10:14:14.503429',NULL),(280,'BackupCreated','Backup','startup_backup_20261008_130525.flb',NULL,'18.8 KB','ServerScheduledJob','2026-10-08 13:05:26.306388','Database backup created successfully (18.8 KB, Encrypted: False).','2026-10-08 13:05:26.306044',NULL),(281,'BackupPruned','Backup','startup_backup_20261002_063027.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261002_063027.flb',NULL,'System','2026-10-08 13:05:26.651733','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-08 13:05:26.651733',NULL),(282,'BackupCreated','Backup','startup_backup_20261009_053338.flb',NULL,'18.9 KB','ServerScheduledJob','2026-10-09 05:33:38.548614','Database backup created successfully (18.9 KB, Encrypted: False).','2026-10-09 05:33:38.548420',NULL),(283,'BackupPruned','Backup','startup_backup_20261002_100512.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261002_100512.flb',NULL,'System','2026-10-09 05:33:38.831748','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-09 05:33:38.831747',NULL),(284,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-09 05:35:07.777863','Invalid password entered for \'admin\'.','2026-10-09 05:35:07.777863',NULL),(285,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-09 05:35:33.329407','Invalid password entered for \'admin\'.','2026-10-09 05:35:33.329406',NULL),(286,'BackupCreated','Backup','startup_backup_20261009_061222.flb',NULL,'19.1 KB','ServerScheduledJob','2026-10-09 06:12:22.432391','Database backup created successfully (19.1 KB, Encrypted: False).','2026-10-09 06:12:22.432088',NULL),(287,'BackupPruned','Backup','startup_backup_20261005_055439.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261005_055439.flb',NULL,'System','2026-10-09 06:12:22.829477','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-09 06:12:22.829476',NULL),(288,'BackupCreated','Backup','startup_backup_20261009_063138.flb',NULL,'19.2 KB','ServerScheduledJob','2026-10-09 06:31:39.299413','Database backup created successfully (19.2 KB, Encrypted: False).','2026-10-09 06:31:39.299068',NULL),(289,'BackupPruned','Backup','startup_backup_20261006_064729.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_064729.flb',NULL,'System','2026-10-09 06:31:39.677927','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-09 06:31:39.677927',NULL),(290,'BackupCreated','Backup','startup_backup_20261012_050703.flb',NULL,'19.2 KB','ServerScheduledJob','2026-10-12 05:07:03.818743','Database backup created successfully (19.2 KB, Encrypted: False).','2026-10-12 05:07:03.818449',NULL),(291,'BackupPruned','Backup','startup_backup_20261006_080517.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_080517.flb',NULL,'System','2026-10-12 05:07:04.216574','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 05:07:04.216573',NULL),(292,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-12 05:12:37.468586','Invalid password entered for \'admin\'.','2026-10-12 05:12:37.468585',NULL),(293,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-12 05:12:44.314931','Invalid password entered for \'admin\'.','2026-10-12 05:12:44.314930',NULL),(294,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-12 05:12:55.262292','Invalid password entered for \'admin\'.','2026-10-12 05:12:55.262291',NULL),(295,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-12 05:13:14.018363','Invalid password entered for \'admin\'.','2026-10-12 05:13:14.018363',NULL),(296,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-12 05:13:21.753553','Invalid password entered for \'admin\'.','2026-10-12 05:13:21.753552',NULL),(297,'BackupCreated','Backup','startup_backup_20261012_051946.flb',NULL,'19.4 KB','ServerScheduledJob','2026-10-12 05:19:47.161659','Database backup created successfully (19.4 KB, Encrypted: False).','2026-10-12 05:19:47.161466',NULL),(298,'BackupPruned','Backup','startup_backup_20261006_082633.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_082633.flb',NULL,'System','2026-10-12 05:19:47.452133','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 05:19:47.452132',NULL),(299,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-12 05:20:47.871760','Owner \'admin\' logged in successfully.','2026-10-12 05:20:47.871759',NULL),(300,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-12 05:22:42.038641','Invalid password entered for \'admin\'.','2026-10-12 05:22:42.038640',NULL),(301,'OwnerLogin','Owner','1',NULL,NULL,'admin','2026-10-12 05:24:09.443532','Owner \'admin\' logged in successfully.','2026-10-12 05:24:09.443532',NULL),(302,'BackupCreated','Backup','startup_backup_20261012_062556.flb',NULL,'19.6 KB','ServerScheduledJob','2026-10-12 06:25:56.646090','Database backup created successfully (19.6 KB, Encrypted: False).','2026-10-12 06:25:56.645711',NULL),(303,'BackupPruned','Backup','startup_backup_20261006_083519.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_083519.flb',NULL,'System','2026-10-12 06:25:57.041750','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 06:25:57.041750',NULL),(304,'BackupCreated','Backup','startup_backup_20261012_073355.flb',NULL,'19.7 KB','ServerScheduledJob','2026-10-12 07:33:55.546454','Database backup created successfully (19.7 KB, Encrypted: False).','2026-10-12 07:33:55.545783',NULL),(305,'BackupPruned','Backup','startup_backup_20261006_083935.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_083935.flb',NULL,'System','2026-10-12 07:33:55.927259','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 07:33:55.927259',NULL),(306,'BackupCreated','Backup','startup_backup_20261012_074650.flb',NULL,'19.8 KB','ServerScheduledJob','2026-10-12 07:46:50.666884','Database backup created successfully (19.8 KB, Encrypted: False).','2026-10-12 07:46:50.666645',NULL),(307,'BackupPruned','Backup','startup_backup_20261006_084219.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_084219.flb',NULL,'System','2026-10-12 07:46:51.055972','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 07:46:51.055971',NULL),(308,'BackupCreated','Backup','startup_backup_20261012_080447.flb',NULL,'19.8 KB','ServerScheduledJob','2026-10-12 08:04:47.596216','Database backup created successfully (19.8 KB, Encrypted: False).','2026-10-12 08:04:47.596009',NULL),(309,'BackupPruned','Backup','startup_backup_20261006_085434.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_085434.flb',NULL,'System','2026-10-12 08:04:47.935518','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 08:04:47.935517',NULL),(310,'PaymentAutoAllocated','Payment','24',NULL,'Auto-allocated KES 3,000.00','Owner','2026-10-12 08:06:14.103196','Auto-allocated payment ID 24 to KCB 456B. Remaining unallocated: KES 0.00','2026-10-12 08:06:14.103195',NULL),(311,'BackupCreated','Backup','startup_backup_20261012_081729.flb',NULL,'20.7 KB','ServerScheduledJob','2026-10-12 08:17:29.702633','Database backup created successfully (20.7 KB, Encrypted: False).','2026-10-12 08:17:29.701977',NULL),(312,'BackupPruned','Backup','startup_backup_20261006_091249.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_091249.flb',NULL,'System','2026-10-12 08:17:30.044709','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 08:17:30.044709',NULL),(313,'ManualTransactionCorrection','bank_transactions','30',NULL,'{\"DriverId\":5,\"VehicleId\":2,\"Reason\":\"Manual override for depositor \"LORNA BLISS\"\",\"LearnedAlias\":False}','Fleet Owner','2026-10-12 08:24:13.677461',NULL,'2026-10-12 08:24:13.677461',NULL),(314,'ConfirmBankTransaction','bank_transactions','30',NULL,'{\"PaymentId\":25,\"DriverId\":5,\"VehicleId\":2,\"Amount\":3000.00}','Owner','2026-10-12 08:24:13.761337',NULL,'2026-10-12 08:24:13.761337',NULL),(315,'PaymentAutoAllocated','Payment','25',NULL,'Auto-allocated KES 3,000.00','Owner','2026-10-12 08:24:13.863963','Auto-allocated payment ID 25 to KCB 456B. Remaining unallocated: KES 0.00','2026-10-12 08:24:13.863963',NULL),(316,'BackupCreated','Backup','startup_backup_20261012_084642.flb',NULL,'21.2 KB','ServerScheduledJob','2026-10-12 08:46:42.784641','Database backup created successfully (21.2 KB, Encrypted: False).','2026-10-12 08:46:42.784445',NULL),(317,'BackupPruned','Backup','startup_backup_20261006_094249.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_094249.flb',NULL,'System','2026-10-12 08:46:43.038977','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 08:46:43.038977',NULL),(318,'BackupCreated','Backup','startup_backup_20261012_090943.flb',NULL,'21.3 KB','ServerScheduledJob','2026-10-12 09:09:43.683059','Database backup created successfully (21.3 KB, Encrypted: False).','2026-10-12 09:09:43.682668',NULL),(319,'BackupPruned','Backup','startup_backup_20261006_094844.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_094844.flb',NULL,'System','2026-10-12 09:09:44.034930','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 09:09:44.034929',NULL),(320,'PaymentAutoAllocated','Payment','26',NULL,'Auto-allocated KES 4,500.00','Owner','2026-10-12 09:10:03.158088','Auto-allocated payment ID 26 to KDG 789C. Remaining unallocated: KES 0.00','2026-10-12 09:10:03.158088',NULL),(321,'BackupCreated','Backup','startup_backup_20261012_131226.flb',NULL,'21.6 KB','ServerScheduledJob','2026-10-12 13:12:26.543939','Database backup created successfully (21.6 KB, Encrypted: False).','2026-10-12 13:12:26.543553',NULL),(322,'BackupPruned','Backup','startup_backup_20261006_095233.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_095233.flb',NULL,'System','2026-10-12 13:12:27.044372','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 13:12:27.044371',NULL),(323,'BackupCreated','Backup','startup_backup_20261012_132006.flb',NULL,'21.6 KB','ServerScheduledJob','2026-10-12 13:20:06.831836','Database backup created successfully (21.6 KB, Encrypted: False).','2026-10-12 13:20:06.831449',NULL),(324,'BackupPruned','Backup','startup_backup_20261006_100606.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_100606.flb',NULL,'System','2026-10-12 13:20:07.103187','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 13:20:07.103186',NULL),(325,'BackupCreated','Backup','startup_backup_20261012_133451.flb',NULL,'21.7 KB','ServerScheduledJob','2026-10-12 13:34:52.108218','Database backup created successfully (21.7 KB, Encrypted: False).','2026-10-12 13:34:52.107971',NULL),(326,'BackupPruned','Backup','startup_backup_20261006_102356.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_102356.flb',NULL,'System','2026-10-12 13:34:52.372543','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 13:34:52.372543',NULL),(327,'BackupCreated','Backup','startup_backup_20261012_134526.flb',NULL,'21.8 KB','ServerScheduledJob','2026-10-12 13:45:27.214955','Database backup created successfully (21.8 KB, Encrypted: False).','2026-10-12 13:45:27.214729',NULL),(328,'BackupPruned','Backup','startup_backup_20261006_103528.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261006_103528.flb',NULL,'System','2026-10-12 13:45:27.482454','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 13:45:27.482454',NULL),(329,'BackupCreated','Backup','startup_backup_20261012_135005.flb',NULL,'21.8 KB','ServerScheduledJob','2026-10-12 13:50:05.382026','Database backup created successfully (21.8 KB, Encrypted: False).','2026-10-12 13:50:05.381725',NULL),(330,'BackupPruned','Backup','startup_backup_20261007_063443.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261007_063443.flb',NULL,'System','2026-10-12 13:50:05.603344','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-12 13:50:05.603344',NULL),(331,'BackupCreated','Backup','startup_backup_20261013_052034.flb',NULL,'21.9 KB','ServerScheduledJob','2026-10-13 05:20:35.251891','Database backup created successfully (21.9 KB, Encrypted: False).','2026-10-13 05:20:35.251660',NULL),(332,'BackupPruned','Backup','startup_backup_20261007_075250.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261007_075250.flb',NULL,'System','2026-10-13 05:20:35.565303','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-13 05:20:35.565303',NULL),(333,'FailedLoginAttempt','Owner','1',NULL,NULL,'System','2026-10-13 05:21:43.773317','Invalid password entered for \'admin\'.','2026-10-13 05:21:43.773316',NULL),(334,'BackupCreated','Backup','startup_backup_20261013_064720.flb',NULL,'22.1 KB','ServerScheduledJob','2026-10-13 06:47:21.092592','Database backup created successfully (22.1 KB, Encrypted: False).','2026-10-13 06:47:21.092362',NULL),(335,'BackupPruned','Backup','startup_backup_20261007_081719.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261007_081719.flb',NULL,'System','2026-10-13 06:47:21.440704','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-13 06:47:21.440704',NULL),(336,'BackupCreated','Backup','startup_backup_20261013_071758.flb',NULL,'22.2 KB','ServerScheduledJob','2026-10-13 07:18:00.215235','Database backup created successfully (22.2 KB, Encrypted: False).','2026-10-13 07:18:00.214907',NULL),(337,'BackupPruned','Backup','startup_backup_20261007_090948.flb','C:\\ProgramData\\FleetLedger\\Backups\\startup_backup_20261007_090948.flb',NULL,'System','2026-10-13 07:18:00.674185','Automated retention policy pruned backup exceeding threshold of 30 backups.','2026-10-13 07:18:00.674185',NULL);
/*!40000 ALTER TABLE `audit_logs` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `bank_import_batches`
--

DROP TABLE IF EXISTS `bank_import_batches`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `bank_import_batches` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `BatchReference` varchar(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `SourceType` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `BankName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ImportDate` datetime(6) NOT NULL,
  `FileName` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `TotalRecords` int NOT NULL,
  `SuccessfulCount` int NOT NULL,
  `DuplicateCount` int NOT NULL,
  `FailedCount` int NOT NULL,
  `ImportedBy` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Status` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ErrorSummary` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_bank_import_batches_BatchReference` (`BatchReference`)
) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `bank_import_batches`
--

LOCK TABLES `bank_import_batches` WRITE;
/*!40000 ALTER TABLE `bank_import_batches` DISABLE KEYS */;
INSERT INTO `bank_import_batches` VALUES (1,'BATCH-LIVE-BANK-API','Csv','Direct Bank API Feed','2026-10-12 08:06:08.382826','Direct_API_Stream',0,0,0,0,'BankAPI','Completed',NULL,'2026-10-12 08:06:08.383068',NULL);
/*!40000 ALTER TABLE `bank_import_batches` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `bank_transactions`
--

DROP TABLE IF EXISTS `bank_transactions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `bank_transactions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `BatchId` int DEFAULT NULL,
  `ExternalTransactionReference` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `TransactionDate` datetime(6) NOT NULL,
  `TransactionTime` time(6) NOT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `Currency` varchar(10) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT 'KES',
  `TransactionType` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `DepositorName` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `RawMessage` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `BankName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `AccountNumber` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `AutomatedResolutionStatus` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Direction` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  `FinalResolutionStatus` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsReversal` tinyint(1) NOT NULL DEFAULT '0',
  `ManualCorrectionReason` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `NormalizedDepositorName` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `OriginalDepositorName` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `OverriddenAt` datetime(6) DEFAULT NULL,
  `OverriddenBy` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PaymentId` int DEFAULT NULL,
  `RawNarration` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `RelatedTransactionId` int DEFAULT NULL,
  `ReversalReason` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ReviewReason` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  `ReviewReasonExplanation` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SourceType` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  `TransactionFingerprint` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  PRIMARY KEY (`Id`),
  KEY `IX_bank_transactions_BatchId` (`BatchId`),
  KEY `IX_bank_transactions_Status` (`Status`),
  KEY `IX_bank_transactions_TransactionDate` (`TransactionDate`),
  KEY `IX_bank_transactions_BankName_ExternalTransactionReference` (`BankName`,`ExternalTransactionReference`),
  KEY `IX_bank_transactions_RelatedTransactionId` (`RelatedTransactionId`),
  KEY `IX_bank_transactions_TransactionFingerprint` (`TransactionFingerprint`),
  CONSTRAINT `FK_bank_transactions_bank_import_batches_BatchId` FOREIGN KEY (`BatchId`) REFERENCES `bank_import_batches` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_bank_transactions_bank_transactions_RelatedTransactionId` FOREIGN KEY (`RelatedTransactionId`) REFERENCES `bank_transactions` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=32 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `bank_transactions`
--

LOCK TABLES `bank_transactions` WRITE;
/*!40000 ALTER TABLE `bank_transactions` DISABLE KEYS */;
INSERT INTO `bank_transactions` VALUES (1,NULL,'EQ260922001','2026-09-22 00:00:00.000000','08:30:00.000000',8500.00,'KES','Deposit','PETER MWANGI',NULL,'Equity Bank',NULL,'Matched','2026-09-22 07:21:48.493119',NULL,NULL,'',NULL,0,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,'',NULL,'',''),(2,NULL,'EQ260922002','2026-09-22 00:00:00.000000','09:15:00.000000',9500.00,'KES','Deposit','J KAMAU',NULL,'Equity Bank',NULL,'Matched','2026-09-22 07:21:48.493376',NULL,NULL,'',NULL,0,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,'',NULL,'',''),(3,NULL,'EQ260922003','2026-09-22 00:00:00.000000','11:45:00.000000',8500.00,'KES','Deposit','J KAMU',NULL,'Equity Bank',NULL,'PendingReview','2026-09-22 07:21:48.493376',NULL,NULL,'',NULL,0,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,'',NULL,'',''),(4,NULL,'EQ260922004','2026-09-22 00:00:00.000000','12:10:00.000000',7500.00,'KES','Deposit','MARY WAMBUI',NULL,'Equity Bank',NULL,'Unmatched','2026-09-22 07:21:48.493376',NULL,NULL,'',NULL,0,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,'',NULL,'',''),(25,NULL,'SIMPLQAFBN','2026-09-24 00:00:00.000000','07:48:32.000000',3000.00,'KES','Deposit','JOHN KAMAU','{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMPLQAFBN\",\"TransTime\":\"20260924074832\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','M-PESA','174379','Confirmed','2026-09-24 07:48:32.605074',NULL,'Matched','Credit','Matched',0,NULL,'JOHN KAMAU','JOHN KAMAU',NULL,NULL,22,'M-PESA C2B: Ref: KCB 456B, Phone: 0712345678',NULL,NULL,'None',NULL,'MpesaC2B','07a43cf099d17f398e531abf7ff47711f161813d7f4dcf8b02cf43f3bfe28f45'),(26,NULL,'SIMPLQAFBN','2026-09-24 00:00:00.000000','07:48:32.000000',3000.00,'KES','Deposit','JOHN KAMAU','{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMPLQAFBN\",\"TransTime\":\"20260924074832\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','M-PESA','174379','Confirmed','2026-09-24 07:48:32.809319',NULL,'Matched','Credit','Matched',0,NULL,'JOHN KAMAU','JOHN KAMAU',NULL,NULL,21,'M-PESA C2B: Ref: KCB 456B, Phone: 0712345678',NULL,NULL,'None',NULL,'MpesaC2B','07a43cf099d17f398e531abf7ff47711f161813d7f4dcf8b02cf43f3bfe28f45'),(27,NULL,'SIMHAEXPL5','2026-09-24 00:00:00.000000','07:49:34.000000',2200.00,'KES','Deposit','UNKNOWN SENDER','{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMHAEXPL5\",\"TransTime\":\"20260924074934\",\"TransAmount\":\"2200.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"UNKNOWN-XYZ\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254799001122\",\"FirstName\":\"UNKNOWN\",\"MiddleName\":null,\"LastName\":\"SENDER\"}','M-PESA','174379','Confirmed','2026-09-24 07:50:39.242728',NULL,'Ambiguous','Credit','ManuallyAssigned',0,'Driver used alternative phone','UNKNOWN SENDER','UNKNOWN SENDER','2026-09-24 07:50:39.243041','Admin Owner',23,'M-PESA C2B (Manual Match): Ref: UNKNOWN-XYZ, Phone: 0799001122',NULL,NULL,'None',NULL,'MpesaC2B','d9ebde3cde23c2b2b9bbfec4791e50607625980869890e7494ecb7559a250116'),(28,1,'BNK-20261012080607-3E3B89','2026-10-12 00:00:00.000000','08:06:08.354819',3000.00,'KES','Deposit','John Kamau',NULL,'Equity Bank',NULL,'AutoReconciled','2026-10-12 08:06:09.061297',NULL,'Matched','Credit','Matched',0,NULL,'JOHN KAMAU','John Kamau',NULL,NULL,24,'Bank Transfer from John Kamau',NULL,NULL,'None',NULL,'BankStatement','eb757bd2a1dfa23bfd8292569ac05eff40ae33caef2a96f4f4e265b6bb5c219c'),(29,1,'BNK-20261012080636-969844','2026-10-12 00:00:00.000000','08:06:36.341194',3000.00,'KES','Deposit','Unknown Person 404',NULL,'Equity Bank',NULL,'NeedsReview','2026-10-12 08:06:36.343470',NULL,'Unmatched','Credit',NULL,0,NULL,'UNKNOWN PERSON 404','Unknown Person 404',NULL,NULL,NULL,'Bank Transfer from Unknown Person 404',NULL,NULL,'UnknownDriver','Depositor \'Unknown Person 404\' does not match any registered driver. Action required by owner.','BankStatement','8f8f9af03fe26dc3bc6b19e436e3710eb3f5f4d7fa4952efe9f0011d9a7ff7af'),(30,1,'BNK-20261012082337-5AD5FA','2026-10-12 00:00:00.000000','08:23:37.077641',3000.00,'KES','Deposit','LORNA BLISS',NULL,'Equity Bank',NULL,'ManuallyReconciled','2026-10-12 08:23:37.110767',NULL,'Unmatched','Credit','ManuallyAssigned',0,'Manual override for depositor \"LORNA BLISS\"','LORNA BLISS','LORNA BLISS','2026-10-12 08:24:13.651945','Fleet Owner',25,'Bank Transfer from LORNA BLISS',NULL,NULL,'None',NULL,'BankStatement','e50f39f6edd3d19f659f2c7bca0249885b636374b39c41905c991802e6446994'),(31,1,'TEST-BANK-RECON-DAVID','2026-10-12 00:00:00.000000','09:10:02.424518',4500.00,'KES','Deposit','David Otieno',NULL,'Equity Bank',NULL,'AutoReconciled','2026-10-12 09:10:02.464171',NULL,'Matched','Credit','Matched',0,NULL,'DAVID OTIENO','David Otieno',NULL,NULL,26,'Bank Transfer from David Otieno',NULL,NULL,'None',NULL,'BankStatement','6a66ac7ca498397c2632f2c3872376241ea0ee4c36b04abb8d3c0f28a0e88ae5');
/*!40000 ALTER TABLE `bank_transactions` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `daily_remittance_adjustments`
--

DROP TABLE IF EXISTS `daily_remittance_adjustments`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `daily_remittance_adjustments` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `DailyRemittanceId` int NOT NULL,
  `AmountAdjustment` decimal(18,2) NOT NULL,
  `Reason` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `AdjustedBy` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `AdjustedAt` datetime(6) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_daily_remittance_adjustments_DailyRemittanceId` (`DailyRemittanceId`),
  CONSTRAINT `FK_daily_remittance_adjustments_daily_remittances_DailyRemittan~` FOREIGN KEY (`DailyRemittanceId`) REFERENCES `daily_remittances` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `daily_remittance_adjustments`
--

LOCK TABLES `daily_remittance_adjustments` WRITE;
/*!40000 ALTER TABLE `daily_remittance_adjustments` DISABLE KEYS */;
/*!40000 ALTER TABLE `daily_remittance_adjustments` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `daily_remittance_driver_shifts`
--

DROP TABLE IF EXISTS `daily_remittance_driver_shifts`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `daily_remittance_driver_shifts` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `DailyRemittanceId` int NOT NULL,
  `DriverId` int NOT NULL,
  `ShiftType` varchar(30) NOT NULL,
  `StartTime` time DEFAULT NULL,
  `EndTime` time DEFAULT NULL,
  `IndicativeTarget` decimal(18,2) NOT NULL DEFAULT '0.00',
  `IsDayOff` tinyint(1) NOT NULL DEFAULT '0',
  `IsReplacementDriver` tinyint(1) NOT NULL DEFAULT '0',
  `Notes` varchar(255) DEFAULT NULL,
  `CreatedAt` datetime NOT NULL,
  `UpdatedAt` datetime DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `DailyRemittanceId` (`DailyRemittanceId`),
  KEY `DriverId` (`DriverId`),
  CONSTRAINT `daily_remittance_driver_shifts_ibfk_1` FOREIGN KEY (`DailyRemittanceId`) REFERENCES `daily_remittances` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `daily_remittance_driver_shifts_ibfk_2` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `daily_remittance_driver_shifts`
--

LOCK TABLES `daily_remittance_driver_shifts` WRITE;
/*!40000 ALTER TABLE `daily_remittance_driver_shifts` DISABLE KEYS */;
/*!40000 ALTER TABLE `daily_remittance_driver_shifts` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `daily_remittances`
--

DROP TABLE IF EXISTS `daily_remittances`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `daily_remittances` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `VehicleId` int NOT NULL,
  `DriverId` int DEFAULT NULL,
  `RemittanceDate` datetime(6) NOT NULL,
  `ExpectedAmount` decimal(18,2) NOT NULL,
  `CachedAllocatedAmount` decimal(18,2) NOT NULL,
  `Status` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `DayStatus` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  `OriginalTarget` decimal(18,2) NOT NULL DEFAULT '0.00',
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_daily_remittances_VehicleId_RemittanceDate` (`VehicleId`,`RemittanceDate`),
  KEY `IX_daily_remittances_DriverId` (`DriverId`),
  CONSTRAINT `FK_daily_remittances_drivers_DriverId` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_daily_remittances_vehicles_VehicleId` FOREIGN KEY (`VehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=48 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `daily_remittances`
--

LOCK TABLES `daily_remittances` WRITE;
/*!40000 ALTER TABLE `daily_remittances` DISABLE KEYS */;
INSERT INTO `daily_remittances` VALUES (1,1,2,'2026-09-22 00:00:00.000000',10000.00,8500.00,'Underpaid',NULL,'2026-09-22 07:21:48.417423',NULL,'',0.00),(2,2,1,'2026-09-22 00:00:00.000000',9500.00,9500.00,'FullyPaid',NULL,'2026-09-22 07:21:48.417667',NULL,'',0.00),(3,3,3,'2026-09-22 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-09-22 07:21:48.417668',NULL,'',0.00),(4,2,1,'2026-09-23 00:00:00.000000',9500.00,0.00,'Pending',NULL,'2026-09-23 07:08:46.658419',NULL,'Open',9500.00),(5,1,2,'2026-09-23 00:00:00.000000',10000.00,0.00,'Pending',NULL,'2026-09-23 07:08:46.673679',NULL,'Open',10000.00),(6,4,NULL,'2026-09-23 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-09-23 07:08:46.677035',NULL,'Open',0.00),(7,3,3,'2026-09-23 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-09-23 07:08:46.680832',NULL,'Open',9000.00),(8,2,1,'2026-09-24 00:00:00.000000',9800.00,3000.00,'Underpaid',NULL,'2026-09-24 06:54:20.654526',NULL,'Open',9800.00),(9,1,2,'2026-09-24 00:00:00.000000',10000.00,2200.00,'Underpaid',NULL,'2026-09-24 06:54:20.669018',NULL,'Open',10000.00),(10,4,NULL,'2026-09-24 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-09-24 06:54:20.671122',NULL,'Open',0.00),(11,3,3,'2026-09-24 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-09-24 06:54:20.673171',NULL,'Open',9000.00),(12,5,NULL,'2026-09-24 00:00:00.000000',0.00,0.00,'FullyPaid',NULL,'2026-09-24 07:27:24.136983',NULL,'Open',0.00),(13,2,1,'2026-09-25 00:00:00.000000',9800.00,0.00,'Pending',NULL,'2026-09-25 06:29:55.462701',NULL,'Open',9800.00),(14,1,2,'2026-09-25 00:00:00.000000',10000.00,0.00,'Pending',NULL,'2026-09-25 06:29:55.525557',NULL,'Open',10000.00),(15,4,NULL,'2026-09-25 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-09-25 06:29:55.530308',NULL,'Open',0.00),(16,3,3,'2026-09-25 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-09-25 06:29:55.539659',NULL,'Open',9000.00),(17,5,NULL,'2026-09-25 00:00:00.000000',0.00,0.00,'FullyPaid',NULL,'2026-09-25 06:29:55.542349',NULL,'Open',0.00),(18,2,1,'2026-09-28 00:00:00.000000',9800.00,0.00,'Pending',NULL,'2026-09-28 08:55:19.937737',NULL,'Open',9800.00),(19,1,2,'2026-09-28 00:00:00.000000',10000.00,0.00,'Pending',NULL,'2026-09-28 08:55:19.955857',NULL,'Open',10000.00),(20,4,NULL,'2026-09-28 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-09-28 08:55:19.958969',NULL,'Open',0.00),(21,3,3,'2026-09-28 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-09-28 08:55:19.964872',NULL,'Open',9000.00),(22,5,NULL,'2026-09-28 00:00:00.000000',0.00,0.00,'FullyPaid',NULL,'2026-09-28 08:55:19.968566',NULL,'Open',0.00),(23,2,1,'2026-09-29 00:00:00.000000',9800.00,0.00,'Pending',NULL,'2026-09-29 06:49:37.780156',NULL,'Open',9800.00),(24,1,2,'2026-09-29 00:00:00.000000',10000.00,0.00,'Pending',NULL,'2026-09-29 06:49:37.794405',NULL,'Open',10000.00),(25,4,NULL,'2026-09-29 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-09-29 06:49:37.797171',NULL,'Open',0.00),(26,3,3,'2026-09-29 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-09-29 06:49:37.802491',NULL,'Open',9000.00),(27,5,NULL,'2026-09-29 00:00:00.000000',0.00,0.00,'FullyPaid',NULL,'2026-09-29 06:49:37.805426',NULL,'Open',0.00),(28,2,5,'2026-10-07 00:00:00.000000',7500.00,0.00,'Pending',NULL,'2026-10-07 06:50:23.905139',NULL,'Open',7500.00),(29,1,2,'2026-10-07 00:00:00.000000',10000.00,0.00,'Pending',NULL,'2026-10-07 06:50:24.006750',NULL,'Open',10000.00),(30,4,NULL,'2026-10-07 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-10-07 06:50:24.009686',NULL,'Open',0.00),(31,3,3,'2026-10-07 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-10-07 06:50:24.015273',NULL,'Open',9000.00),(32,5,NULL,'2026-10-07 00:00:00.000000',0.00,0.00,'FullyPaid',NULL,'2026-10-07 06:50:24.019966',NULL,'Open',0.00),(33,2,1,'2026-10-08 00:00:00.000000',7500.00,0.00,'Pending',NULL,'2026-10-08 13:09:46.424125',NULL,'Open',7500.00),(34,1,2,'2026-10-08 00:00:00.000000',10000.00,0.00,'Pending',NULL,'2026-10-08 13:09:46.453999',NULL,'Open',10000.00),(35,4,NULL,'2026-10-08 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-10-08 13:09:46.456851',NULL,'Open',0.00),(36,3,3,'2026-10-08 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-10-08 13:09:46.461290',NULL,'Open',9000.00),(37,5,NULL,'2026-10-08 00:00:00.000000',0.00,0.00,'FullyPaid',NULL,'2026-10-08 13:09:46.463166',NULL,'Open',0.00),(38,2,1,'2026-10-09 00:00:00.000000',7500.00,0.00,'Pending',NULL,'2026-10-09 05:36:32.316851',NULL,'Open',7500.00),(39,1,2,'2026-10-09 00:00:00.000000',10000.00,0.00,'Pending',NULL,'2026-10-09 05:36:32.498148',NULL,'Open',10000.00),(40,4,NULL,'2026-10-09 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-10-09 05:36:32.512099',NULL,'Open',0.00),(41,3,3,'2026-10-09 00:00:00.000000',9000.00,0.00,'Pending',NULL,'2026-10-09 05:36:32.520457',NULL,'Open',9000.00),(42,5,NULL,'2026-10-09 00:00:00.000000',0.00,0.00,'FullyPaid',NULL,'2026-10-09 05:36:32.526972',NULL,'Open',0.00),(43,2,1,'2026-10-12 00:00:00.000000',7500.00,6000.00,'Underpaid',NULL,'2026-10-12 06:38:19.401576',NULL,'Open',7500.00),(44,1,2,'2026-10-12 00:00:00.000000',10000.00,0.00,'Pending',NULL,'2026-10-12 06:38:19.470164',NULL,'Open',10000.00),(45,4,NULL,'2026-10-12 00:00:00.000000',0.00,0.00,'Exempted',NULL,'2026-10-12 06:38:19.473152',NULL,'Open',0.00),(46,3,3,'2026-10-12 00:00:00.000000',9000.00,4500.00,'Underpaid',NULL,'2026-10-12 06:38:19.478421',NULL,'Open',9000.00),(47,5,NULL,'2026-10-12 00:00:00.000000',0.00,0.00,'FullyPaid',NULL,'2026-10-12 06:38:19.481346',NULL,'Open',0.00);
/*!40000 ALTER TABLE `daily_remittances` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `driver_compliance_records`
--

DROP TABLE IF EXISTS `driver_compliance_records`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `driver_compliance_records` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `DriverId` int NOT NULL,
  `DocumentType` varchar(100) NOT NULL,
  `ReferenceNumber` varchar(100) NOT NULL,
  `ExpiryDate` datetime DEFAULT NULL,
  `Status` varchar(20) NOT NULL,
  `Notes` varchar(500) DEFAULT NULL,
  `DocumentUrl` varchar(500) DEFAULT NULL,
  `CreatedAt` datetime NOT NULL,
  `UpdatedAt` datetime DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `DriverId` (`DriverId`),
  CONSTRAINT `driver_compliance_records_ibfk_1` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `driver_compliance_records`
--

LOCK TABLES `driver_compliance_records` WRITE;
/*!40000 ALTER TABLE `driver_compliance_records` DISABLE KEYS */;
/*!40000 ALTER TABLE `driver_compliance_records` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `driver_payment_names`
--

DROP TABLE IF EXISTS `driver_payment_names`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `driver_payment_names` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `DriverId` int NOT NULL,
  `RecognizedName` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `NormalizedName` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `IsPrimary` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_driver_payment_names_NormalizedName` (`NormalizedName`),
  KEY `IX_driver_payment_names_DriverId` (`DriverId`),
  CONSTRAINT `FK_driver_payment_names_drivers_DriverId` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=11 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `driver_payment_names`
--

LOCK TABLES `driver_payment_names` WRITE;
/*!40000 ALTER TABLE `driver_payment_names` DISABLE KEYS */;
INSERT INTO `driver_payment_names` VALUES (1,1,'JOHN KAMAU','JOHN KAMAU',1,'2026-09-22 07:21:48.307431',NULL),(2,1,'J KAMAU','J KAMAU',0,'2026-09-22 07:21:48.307554',NULL),(3,1,'KAMAU JOHN','KAMAU JOHN',0,'2026-09-22 07:21:48.307554',NULL),(4,2,'PETER MWANGI','PETER MWANGI',1,'2026-09-22 07:21:48.307555',NULL),(6,3,'DAVID OTIENO','DAVID OTIENO',1,'2026-09-22 07:21:48.307562',NULL),(7,3,'OTIENO D','OTIENO D',0,'2026-09-22 07:21:48.307562',NULL),(8,2,'UNKNOWN SENDER','UNKNOWN SENDER',0,'2026-09-24 07:50:39.384515',NULL),(10,5,'LORNA NJERI','LORNA NJERI',1,'2026-09-29 11:47:58.361903',NULL);
/*!40000 ALTER TABLE `driver_payment_names` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `driver_vehicle_assignments`
--

DROP TABLE IF EXISTS `driver_vehicle_assignments`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `driver_vehicle_assignments` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `DriverId` int NOT NULL,
  `VehicleId` int NOT NULL,
  `StartDate` datetime(6) NOT NULL,
  `EndDate` datetime(6) DEFAULT NULL,
  `DailyTarget` decimal(18,2) NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IsActive` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `CreatedBy` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  `UpdatedBy` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsCoDriver` tinyint(1) NOT NULL DEFAULT '0',
  `ShiftType` varchar(30) NOT NULL DEFAULT 'FullDay',
  PRIMARY KEY (`Id`),
  KEY `IX_driver_vehicle_assignments_DriverId_StartDate_EndDate` (`DriverId`,`StartDate`,`EndDate`),
  KEY `IX_driver_vehicle_assignments_VehicleId_StartDate_EndDate` (`VehicleId`,`StartDate`,`EndDate`),
  CONSTRAINT `FK_driver_vehicle_assignments_drivers_DriverId` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE RESTRICT,
  CONSTRAINT `FK_driver_vehicle_assignments_vehicles_VehicleId` FOREIGN KEY (`VehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=10 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `driver_vehicle_assignments`
--

LOCK TABLES `driver_vehicle_assignments` WRITE;
/*!40000 ALTER TABLE `driver_vehicle_assignments` DISABLE KEYS */;
INSERT INTO `driver_vehicle_assignments` VALUES (1,1,1,'2026-01-01 00:00:00.000000','2026-06-30 00:00:00.000000',10000.00,'First contract driving KDA 123A',0,'2026-09-22 07:21:48.347539',NULL,NULL,'Ended',NULL,0,'FullDay'),(2,1,2,'2026-07-01 00:00:00.000000','2026-10-07 00:00:00.000000',9800.00,'Current assignment driving KCB 456B - updated',0,'2026-09-22 07:21:48.347765','2026-10-07 08:30:01.610418',NULL,'Ended','Owner',0,'FullDay'),(3,2,1,'2026-07-01 00:00:00.000000','2026-09-22 00:00:00.000000',10000.00,'Took over KDA 123A from July; Ended automatically due to vehicle status transition to Decommissioned (Effective: 2026-09-23).',0,'2026-09-22 07:21:48.347765','2026-09-23 13:17:45.856094',NULL,'Ended','Owner',0,'FullDay'),(4,3,3,'2026-03-01 00:00:00.000000',NULL,9000.00,'Operating KDG 789C Rongai route',1,'2026-09-22 07:21:48.347766',NULL,NULL,'Active',NULL,0,'FullDay'),(5,2,1,'2026-09-23 00:00:00.000000',NULL,10000.00,'Reassigned after recommissioning',1,'2026-09-23 13:21:10.092137',NULL,'Fleet Owner','Active',NULL,0,'FullDay'),(6,5,2,'2026-09-30 00:00:00.000000',NULL,7500.00,'',0,'2026-09-30 06:27:42.671811','2026-10-06 07:53:39.847977','Fleet Owner','Ended','Owner',1,'FullDay'),(7,5,2,'2026-10-06 00:00:00.000000','2026-10-06 00:00:00.000000',7500.00,'Co-driver shift',0,'2026-10-06 08:42:48.388431','2026-10-06 08:55:01.183113','Fleet Owner','Ended','Owner',1,'FullDay'),(8,5,2,'2026-10-06 00:00:00.000000',NULL,7500.00,NULL,1,'2026-10-06 08:57:23.808632',NULL,'Fleet Owner','Active',NULL,1,'FullDay'),(9,1,2,'2026-10-07 00:00:00.000000',NULL,7500.00,NULL,1,'2026-10-07 08:38:31.803690',NULL,'Fleet Owner','Active',NULL,0,'FullDay');
/*!40000 ALTER TABLE `driver_vehicle_assignments` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `drivers`
--

DROP TABLE IF EXISTS `drivers`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `drivers` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `FullName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `NationalId` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `PhoneNumber` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `AlternativePhone` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Address` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `EmploymentStartDate` datetime(6) NOT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `PhotoUrl` varchar(500) DEFAULT NULL,
  `NationalIdImageUrl` varchar(500) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_drivers_NationalId` (`NationalId`)
) ENGINE=InnoDB AUTO_INCREMENT=6 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `drivers`
--

LOCK TABLES `drivers` WRITE;
/*!40000 ALTER TABLE `drivers` DISABLE KEYS */;
INSERT INTO `drivers` VALUES (1,'John Kamau','28475910','0712345678',NULL,'Kasarani, Nairobi','2024-01-01 00:00:00.000000','Active',NULL,'2026-09-22 07:21:48.256165',NULL,NULL,NULL),(2,'Peter Mwangi','29384756','0723456789',NULL,'Kitengela, Kajiado','2024-02-15 00:00:00.000000','Active',NULL,'2026-09-22 07:21:48.256355',NULL,NULL,NULL),(3,'David Otieno','30192837','0734567890',NULL,'Rongai, Kajiado','2024-03-01 00:00:00.000000','Active',NULL,'2026-09-22 07:21:48.256356',NULL,NULL,NULL),(5,'Lorna Njoki','2356478','0728856166',NULL,'Vishnu Industrial Park Oppposite Spurmall along Thika','2026-09-29 00:00:00.000000','Active',NULL,'2026-09-29 11:47:58.299773',NULL,'/uploads/drivers/driver_5_639262792785199687.jpeg',NULL);
/*!40000 ALTER TABLE `drivers` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `expenses`
--

DROP TABLE IF EXISTS `expenses`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `expenses` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `VehicleId` int DEFAULT NULL,
  `ExpenseScope` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ExpenseDate` datetime(6) NOT NULL,
  `Category` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `Description` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `PaymentMethod` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Reference` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Supplier` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ReceiptPath` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `FuelLitres` decimal(18,2) DEFAULT NULL,
  `OdometerReading` int DEFAULT NULL,
  `PricePerLitre` decimal(18,2) DEFAULT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  `VoidReason` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `VoidedAt` datetime(6) DEFAULT NULL,
  `VoidedBy` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_expenses_ExpenseScope_ExpenseDate` (`ExpenseScope`,`ExpenseDate`),
  KEY `IX_expenses_VehicleId_ExpenseDate` (`VehicleId`,`ExpenseDate`),
  CONSTRAINT `FK_expenses_vehicles_VehicleId` FOREIGN KEY (`VehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=4 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `expenses`
--

LOCK TABLES `expenses` WRITE;
/*!40000 ALTER TABLE `expenses` DISABLE KEYS */;
INSERT INTO `expenses` VALUES (1,1,'Vehicle','2026-09-22 00:00:00.000000','Fuel',3500.00,'Daily Diesel Refill (Shell Thika Rd)','Cash',NULL,NULL,NULL,NULL,'2026-09-22 07:21:48.547753',NULL,NULL,NULL,NULL,'',NULL,NULL,NULL),(2,4,'Vehicle','2026-09-22 00:00:00.000000','Repairs',14500.00,'Brake pad replacement & drum machining','Cash',NULL,NULL,NULL,NULL,'2026-09-22 07:21:48.547960',NULL,NULL,NULL,NULL,'',NULL,NULL,NULL),(3,NULL,'FleetGeneral','2026-09-22 00:00:00.000000','AdminOverhead',3000.00,'Fleet Office Internet & Stationery','Cash',NULL,NULL,NULL,NULL,'2026-09-22 07:21:48.547961',NULL,NULL,NULL,NULL,'',NULL,NULL,NULL);
/*!40000 ALTER TABLE `expenses` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `maintenance_records`
--

DROP TABLE IF EXISTS `maintenance_records`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `maintenance_records` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `VehicleId` int NOT NULL,
  `ServiceDate` datetime(6) NOT NULL,
  `MaintenanceType` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Description` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Mileage` int NOT NULL,
  `Cost` decimal(18,2) NOT NULL,
  `Garage` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `NextServiceDate` datetime(6) DEFAULT NULL,
  `NextServiceMileage` int DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `CompletedDate` datetime(6) DEFAULT NULL,
  `ExpenseId` int DEFAULT NULL,
  `InvoiceNumber` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  `TechnicianNotes` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_maintenance_records_ExpenseId` (`ExpenseId`),
  KEY `IX_maintenance_records_VehicleId` (`VehicleId`),
  CONSTRAINT `FK_maintenance_records_expenses_ExpenseId` FOREIGN KEY (`ExpenseId`) REFERENCES `expenses` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_maintenance_records_vehicles_VehicleId` FOREIGN KEY (`VehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `maintenance_records`
--

LOCK TABLES `maintenance_records` WRITE;
/*!40000 ALTER TABLE `maintenance_records` DISABLE KEYS */;
/*!40000 ALTER TABLE `maintenance_records` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `mpesa_transactions`
--

DROP TABLE IF EXISTS `mpesa_transactions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `mpesa_transactions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `TransId` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `TransactionType` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `TransTime` datetime(6) NOT NULL,
  `TransAmount` decimal(18,2) NOT NULL,
  `BusinessShortCode` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `BillRefNumber` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Msisdn` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `FirstName` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `MiddleName` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `LastName` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `OrgAccountBalance` decimal(65,30) DEFAULT NULL,
  `ThirdPartyTransId` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `RawPayload` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ReceivedAt` datetime(6) NOT NULL,
  `IsSimulation` tinyint(1) NOT NULL,
  `ProcessingStatus` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ReviewReason` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ProcessingError` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `RetryCount` int NOT NULL,
  `LastProcessingAttempt` datetime(6) DEFAULT NULL,
  `MatchedDriverId` int DEFAULT NULL,
  `MatchedVehicleId` int DEFAULT NULL,
  `AssignmentId` int DEFAULT NULL,
  `MatchingMethod` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `MatchingConfidence` decimal(5,2) NOT NULL,
  `BankTransactionId` int DEFAULT NULL,
  `PaymentId` int DEFAULT NULL,
  `ReviewedBy` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ReviewedAt` datetime(6) DEFAULT NULL,
  `ManualOverrideReason` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_mpesa_transactions_TransId` (`TransId`),
  KEY `IX_mpesa_transactions_AssignmentId` (`AssignmentId`),
  KEY `IX_mpesa_transactions_BankTransactionId` (`BankTransactionId`),
  KEY `IX_mpesa_transactions_MatchedDriverId` (`MatchedDriverId`),
  KEY `IX_mpesa_transactions_MatchedVehicleId` (`MatchedVehicleId`),
  KEY `IX_mpesa_transactions_Msisdn` (`Msisdn`),
  KEY `IX_mpesa_transactions_PaymentId` (`PaymentId`),
  KEY `IX_mpesa_transactions_ProcessingStatus` (`ProcessingStatus`),
  KEY `IX_mpesa_transactions_TransTime` (`TransTime`),
  CONSTRAINT `FK_mpesa_transactions_bank_transactions_BankTransactionId` FOREIGN KEY (`BankTransactionId`) REFERENCES `bank_transactions` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_mpesa_transactions_driver_vehicle_assignments_AssignmentId` FOREIGN KEY (`AssignmentId`) REFERENCES `driver_vehicle_assignments` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_mpesa_transactions_drivers_MatchedDriverId` FOREIGN KEY (`MatchedDriverId`) REFERENCES `drivers` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_mpesa_transactions_payments_PaymentId` FOREIGN KEY (`PaymentId`) REFERENCES `payments` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_mpesa_transactions_vehicles_MatchedVehicleId` FOREIGN KEY (`MatchedVehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=12 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `mpesa_transactions`
--

LOCK TABLES `mpesa_transactions` WRITE;
/*!40000 ALTER TABLE `mpesa_transactions` DISABLE KEYS */;
INSERT INTO `mpesa_transactions` VALUES (1,'SIMK9FL7I2','CustomerPayBillOnline','2026-09-24 06:54:18.000000',3000.00,'174379','KDA 123A','0712345678','Peter',NULL,'Mwangi',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMK9FL7I2\",\"TransTime\":\"20260924065418\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KDA 123A\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"Peter\",\"MiddleName\":null,\"LastName\":\"Mwangi\"}','2026-09-24 06:54:18.417741',1,'NeedsReview','Driver \'John Kamau\' was not assigned to vehicle \'KDA 123A\' on transaction date 2026-09-24 (Vehicle driver on that date: Peter Mwangi).',NULL,0,'2026-09-24 06:54:19.055188',1,1,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 06:54:18.416181',NULL),(2,'SIMZ8UYC7O','CustomerPayBillOnline','2026-09-24 06:57:04.000000',3000.00,'174379','KCB 456B','0712345678','JOHN',NULL,'KAMAU',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMZ8UYC7O\",\"TransTime\":\"20260924065704\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','2026-09-24 06:57:04.738331',1,'Failed',NULL,'The connection is already in a transaction and cannot participate in another transaction.',1,'2026-09-24 06:57:07.794475',NULL,NULL,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 06:57:04.738215',NULL),(3,'SIM9V5F63Z','CustomerPayBillOnline','2026-09-24 06:57:49.000000',3000.00,'174379','KCB 456B','0712345678','JOHN',NULL,'KAMAU',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIM9V5F63Z\",\"TransTime\":\"20260924065749\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','2026-09-24 06:57:49.477301',1,'Failed',NULL,'The connection is already in a transaction and cannot participate in another transaction.',1,'2026-09-24 06:57:49.822691',NULL,NULL,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 06:57:49.477258',NULL),(4,'SIMLR98UAE','CustomerPayBillOnline','2026-09-24 06:59:05.000000',3000.00,'174379','KCB 456B','0712345678','JOHN',NULL,'KAMAU',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMLR98UAE\",\"TransTime\":\"20260924065905\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','2026-09-24 06:59:05.154251',1,'Failed',NULL,'The connection is already in a transaction and cannot participate in another transaction.',1,'2026-09-24 06:59:05.523550',NULL,NULL,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 06:59:05.154130',NULL),(5,'SIM9AR8CZ6','CustomerPayBillOnline','2026-09-24 06:59:27.000000',2800.00,'174379','UNREGISTERED-VEHICLE-999','0700000000','BENSON',NULL,'TEST',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIM9AR8CZ6\",\"TransTime\":\"20260924065927\",\"TransAmount\":\"2800.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"UNREGISTERED-VEHICLE-999\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254700000000\",\"FirstName\":\"BENSON\",\"MiddleName\":null,\"LastName\":\"TEST\"}','2026-09-24 06:59:27.384307',1,'NeedsReview','Neither vehicle nor driver could be identified from BillRef \'UNREGISTERED-VEHICLE-999\', MSISDN \'0700000000\', or depositor \'BENSON TEST\'.',NULL,0,'2026-09-24 06:59:27.703316',NULL,NULL,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 06:59:27.384272',NULL),(6,'SIMYN6J3LA','CustomerPayBillOnline','2026-09-24 07:27:22.000000',3000.00,'174379','KCB 456B','0712345678','JOHN',NULL,'KAMAU',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMYN6J3LA\",\"TransTime\":\"20260924072722\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','2026-09-24 07:27:23.027048',1,'Failed',NULL,'The connection is already in a transaction and cannot participate in another transaction.',1,'2026-09-24 07:27:23.403939',NULL,NULL,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 07:27:23.025122',NULL),(7,'SIMTEM9K4F','CustomerPayBillOnline','2026-09-24 07:28:47.000000',3000.00,'174379','KCB 456B','0712345678','JOHN',NULL,'KAMAU',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMTEM9K4F\",\"TransTime\":\"20260924072847\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','2026-09-24 07:28:47.164016',1,'Failed',NULL,'The connection is already in a transaction and cannot participate in another transaction.',1,'2026-09-24 07:28:47.527062',NULL,NULL,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 07:28:47.163983',NULL),(8,'SIME7YN40P','CustomerPayBillOnline','2026-09-24 07:29:29.000000',3000.00,'174379','KCB 456B','0712345678','JOHN',NULL,'KAMAU',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIME7YN40P\",\"TransTime\":\"20260924072929\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','2026-09-24 07:29:29.617385',1,'Failed',NULL,'The connection is already in a transaction and cannot participate in another transaction.',1,'2026-09-24 07:29:29.956697',NULL,NULL,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 07:29:29.617364',NULL),(9,'SIM4N9VZWV','CustomerPayBillOnline','2026-09-24 07:30:30.000000',2500.00,'174379','UNKNOWN-CAR','0700999888','UNKNOWN',NULL,'SENDER',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIM4N9VZWV\",\"TransTime\":\"20260924073030\",\"TransAmount\":\"2500.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"UNKNOWN-CAR\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254700999888\",\"FirstName\":\"UNKNOWN\",\"MiddleName\":null,\"LastName\":\"SENDER\"}','2026-09-24 07:30:30.301628',1,'NeedsReview','Neither vehicle nor driver could be identified from BillRef \'UNKNOWN-CAR\', MSISDN \'0700999888\', or depositor \'UNKNOWN SENDER\'.',NULL,0,'2026-09-24 07:30:30.573261',NULL,NULL,NULL,NULL,0.00,NULL,NULL,NULL,NULL,NULL,'2026-09-24 07:30:30.301601',NULL),(10,'SIMPLQAFBN','CustomerPayBillOnline','2026-09-24 07:48:32.000000',3000.00,'174379','KCB 456B','0712345678','JOHN',NULL,'KAMAU',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMPLQAFBN\",\"TransTime\":\"20260924074832\",\"TransAmount\":\"3000.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"KCB 456B\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254712345678\",\"FirstName\":\"JOHN\",\"MiddleName\":null,\"LastName\":\"KAMAU\"}','2026-09-24 07:48:32.071580',1,'Allocated',NULL,NULL,0,'2026-09-24 07:48:32.754343',1,2,2,'BillRef+Phone',95.00,25,22,NULL,NULL,NULL,'2026-09-24 07:48:32.070250',NULL),(11,'SIMHAEXPL5','CustomerPayBillOnline','2026-09-24 07:49:34.000000',2200.00,'174379','UNKNOWN-XYZ','0799001122','UNKNOWN',NULL,'SENDER',150000.000000000000000000000000000000,NULL,'{\"TransactionType\":\"CustomerPayBillOnline\",\"TransID\":\"SIMHAEXPL5\",\"TransTime\":\"20260924074934\",\"TransAmount\":\"2200.00\",\"BusinessShortCode\":\"174379\",\"BillRefNumber\":\"UNKNOWN-XYZ\",\"InvoiceNumber\":null,\"OrgAccountBalance\":\"150000.00\",\"ThirdPartyTransID\":null,\"MSISDN\":\"254799001122\",\"FirstName\":\"UNKNOWN\",\"MiddleName\":null,\"LastName\":\"SENDER\"}','2026-09-24 07:49:34.593249',1,'Allocated','Neither vehicle nor driver could be identified from BillRef \'UNKNOWN-XYZ\', MSISDN \'0799001122\', or depositor \'UNKNOWN SENDER\'.',NULL,0,'2026-09-24 07:49:34.927445',2,1,NULL,'ManualReview',100.00,27,23,'Admin Owner','2026-09-24 07:50:39.388789','Driver used alternative phone','2026-09-24 07:49:34.593200',NULL);
/*!40000 ALTER TABLE `mpesa_transactions` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `notifications`
--

DROP TABLE IF EXISTS `notifications`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `notifications` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Title` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Message` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `NotificationType` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Severity` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `RelatedEntity` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `RelatedEntityId` int DEFAULT NULL,
  `IsRead` tinyint(1) NOT NULL,
  `DueDate` datetime(6) DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_notifications_IsRead` (`IsRead`)
) ENGINE=InnoDB AUTO_INCREMENT=5 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `notifications`
--

LOCK TABLES `notifications` WRITE;
/*!40000 ALTER TABLE `notifications` DISABLE KEYS */;
INSERT INTO `notifications` VALUES (1,'M-PESA Payment Received','KES 3,000.00 received from John Kamau for KCB 456B (Ref: SIMPLQAFBN).','PaymentAlert','Info','Payment',21,0,NULL,'2026-09-24 07:48:33.598518',NULL),(2,'M-PESA Payment Received','KES 3,000.00 received from John Kamau for KCB 456B (Ref: SIMPLQAFBN).','PaymentAlert','Info','Payment',22,0,NULL,'2026-09-24 07:48:33.840302',NULL),(3,'Payment Requires Review: Unknown Person 404 (KES 3,000.00)','Bank credit of KES 3,000.00 received on 12 Oct 2026 from \'Unknown Person 404\' could not be automatically reconciled.\n\nReason: Depositor \'Unknown Person 404\' does not match any registered driver. Action required by owner.','UnmatchedTransaction','Warning','BankTransaction',29,0,NULL,'2026-10-12 08:06:36.993359',NULL),(4,'Payment Requires Review: LORNA BLISS (KES 3,000.00)','Bank credit of KES 3,000.00 received on 12 Oct 2026 from \'LORNA BLISS\' could not be automatically reconciled.\n\nReason: Depositor \'LORNA BLISS\' does not match any registered driver. Action required by owner.','UnmatchedTransaction','Warning','BankTransaction',30,0,NULL,'2026-10-12 08:23:37.317552',NULL);
/*!40000 ALTER TABLE `notifications` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `owners`
--

DROP TABLE IF EXISTS `owners`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `owners` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Username` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `PasswordHash` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `PasswordSalt` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `FullName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Email` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PhoneNumber` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `LastLoginAt` datetime(6) DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `Role` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_owners_Username` (`Username`)
) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `owners`
--

LOCK TABLES `owners` WRITE;
/*!40000 ALTER TABLE `owners` DISABLE KEYS */;
INSERT INTO `owners` VALUES (1,'admin','NQxVYUZ6KuqaJLExXLyokUOCruqD0deKn/3DfcGawKiNDgNhES2iTXRTpfH2wr7IN5+Vqr7jjCH9mQIVbN3qIw==','BnqnQrZYOCodE8XGpUE/4KhIpn8h8/r+SRX1Y/xPQp4=','Admin Owner',NULL,'0712345678','2026-10-12 05:24:09.435590','2026-09-23 06:37:50.677790',NULL,'Admin');
/*!40000 ALTER TABLE `owners` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `payment_allocations`
--

DROP TABLE IF EXISTS `payment_allocations`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `payment_allocations` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `PaymentId` int NOT NULL,
  `DailyRemittanceId` int NOT NULL,
  `AllocatedAmount` decimal(18,2) NOT NULL,
  `AllocationDate` datetime(6) NOT NULL,
  `Notes` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `ReversalReason` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ReversedAt` datetime(6) DEFAULT NULL,
  `ReversedBy` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT '',
  PRIMARY KEY (`Id`),
  KEY `IX_payment_allocations_DailyRemittanceId` (`DailyRemittanceId`),
  KEY `IX_payment_allocations_PaymentId` (`PaymentId`),
  KEY `IX_payment_allocations_PaymentId_DailyRemittanceId` (`PaymentId`,`DailyRemittanceId`),
  CONSTRAINT `FK_payment_allocations_daily_remittances_DailyRemittanceId` FOREIGN KEY (`DailyRemittanceId`) REFERENCES `daily_remittances` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_payment_allocations_payments_PaymentId` FOREIGN KEY (`PaymentId`) REFERENCES `payments` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=7 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `payment_allocations`
--

LOCK TABLES `payment_allocations` WRITE;
/*!40000 ALTER TABLE `payment_allocations` DISABLE KEYS */;
INSERT INTO `payment_allocations` VALUES (1,21,8,3000.00,'2026-09-24 07:48:33.354526','M-PESA C2B Ref SIMPLQAFBN','2026-09-24 07:48:33.354270',NULL,NULL,NULL,NULL,'Active'),(2,22,8,3000.00,'2026-09-24 07:48:33.798347','M-PESA C2B Ref SIMPLQAFBN','2026-09-24 07:48:33.798347',NULL,NULL,NULL,NULL,'Active'),(3,23,9,2200.00,'2026-09-24 07:50:39.275937','Manual M-PESA Ref SIMHAEXPL5','2026-09-24 07:50:39.275936',NULL,NULL,NULL,NULL,'Active'),(4,24,43,3000.00,'2026-10-12 08:06:13.229687','Auto-allocated on 2026-10-12','2026-10-12 08:06:13.229447',NULL,NULL,NULL,NULL,'Active'),(5,25,43,3000.00,'2026-10-12 08:24:13.815504','Auto-allocated on 2026-10-12','2026-10-12 08:24:13.815282',NULL,NULL,NULL,NULL,'Active'),(6,26,46,4500.00,'2026-10-12 09:10:03.092589','Auto-allocated on 2026-10-12','2026-10-12 09:10:03.092363',NULL,NULL,NULL,NULL,'Active');
/*!40000 ALTER TABLE `payment_allocations` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `payment_match_reviews`
--

DROP TABLE IF EXISTS `payment_match_reviews`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `payment_match_reviews` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `BankTransactionId` int NOT NULL,
  `PaymentId` int DEFAULT NULL,
  `ReviewType` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `CandidateDriverId` int DEFAULT NULL,
  `AssignedDriverId` int DEFAULT NULL,
  `AssignedVehicleId` int DEFAULT NULL,
  `ConfidenceScore` decimal(5,2) NOT NULL,
  `ReviewedBy` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ReasonOrNotes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_payment_match_reviews_AssignedDriverId` (`AssignedDriverId`),
  KEY `IX_payment_match_reviews_AssignedVehicleId` (`AssignedVehicleId`),
  KEY `IX_payment_match_reviews_BankTransactionId` (`BankTransactionId`),
  KEY `IX_payment_match_reviews_CandidateDriverId` (`CandidateDriverId`),
  KEY `IX_payment_match_reviews_PaymentId` (`PaymentId`),
  CONSTRAINT `FK_payment_match_reviews_bank_transactions_BankTransactionId` FOREIGN KEY (`BankTransactionId`) REFERENCES `bank_transactions` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_payment_match_reviews_drivers_AssignedDriverId` FOREIGN KEY (`AssignedDriverId`) REFERENCES `drivers` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_payment_match_reviews_drivers_CandidateDriverId` FOREIGN KEY (`CandidateDriverId`) REFERENCES `drivers` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_payment_match_reviews_payments_PaymentId` FOREIGN KEY (`PaymentId`) REFERENCES `payments` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_payment_match_reviews_vehicles_AssignedVehicleId` FOREIGN KEY (`AssignedVehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `payment_match_reviews`
--

LOCK TABLES `payment_match_reviews` WRITE;
/*!40000 ALTER TABLE `payment_match_reviews` DISABLE KEYS */;
INSERT INTO `payment_match_reviews` VALUES (1,30,NULL,'ConfirmedMatch',NULL,5,2,100.00,'Fleet Owner','Manual override for depositor \"LORNA BLISS\"','2026-10-12 08:24:13.652245',NULL);
/*!40000 ALTER TABLE `payment_match_reviews` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `payments`
--

DROP TABLE IF EXISTS `payments`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `payments` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `BankTransactionId` int DEFAULT NULL,
  `DriverId` int NOT NULL,
  `VehicleId` int NOT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `PaymentDate` datetime(6) NOT NULL,
  `MatchingMethod` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `MatchingConfidence` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Status` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_payments_BankTransactionId` (`BankTransactionId`),
  KEY `IX_payments_DriverId_PaymentDate` (`DriverId`,`PaymentDate`),
  KEY `IX_payments_VehicleId_PaymentDate` (`VehicleId`,`PaymentDate`),
  CONSTRAINT `FK_payments_bank_transactions_BankTransactionId` FOREIGN KEY (`BankTransactionId`) REFERENCES `bank_transactions` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_payments_drivers_DriverId` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE RESTRICT,
  CONSTRAINT `FK_payments_vehicles_VehicleId` FOREIGN KEY (`VehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=27 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `payments`
--

LOCK TABLES `payments` WRITE;
/*!40000 ALTER TABLE `payments` DISABLE KEYS */;
INSERT INTO `payments` VALUES (21,26,1,2,3000.00,'2026-09-24 00:00:00.000000','MpesaC2BAuto','High','Confirmed','Auto-allocated from M-Pesa C2B callback SIMPLQAFBN (BillRef: KCB 456B)','2026-09-24 07:48:33.074546',NULL),(22,25,1,2,3000.00,'2026-09-24 00:00:00.000000','MpesaC2BAuto','High','Confirmed','Auto-allocated from M-Pesa C2B callback SIMPLQAFBN (BillRef: KCB 456B)','2026-09-24 07:48:33.780511',NULL),(23,27,2,1,2200.00,'2026-09-24 00:00:00.000000','ManualAssignment','Manual','Confirmed','Manually approved M-Pesa C2B SIMHAEXPL5. Reason: Driver used alternative phone','2026-09-24 07:50:39.263700',NULL),(24,28,1,2,3000.00,'2026-10-12 00:00:00.000000','ExactAlias','High','Confirmed','Auto-matched from Bank API: Depositor \'John Kamau\' -> Driver \'John Kamau\', Vehicle \'KCB 456B\'','2026-10-12 08:06:11.386927',NULL),(25,30,5,2,3000.00,'2026-10-12 00:00:00.000000','ManualAssignment','High','Confirmed','Confirmed from Equity Bank reference \'BNK-20261012082337-5AD5FA\'','2026-10-12 08:24:13.728457',NULL),(26,31,3,3,4500.00,'2026-10-12 00:00:00.000000','ExactAlias','High','Confirmed','Auto-matched from Bank API: Depositor \'David Otieno\' -> Driver \'David Otieno\', Vehicle \'KDG 789C\'','2026-10-12 09:10:02.929851',NULL);
/*!40000 ALTER TABLE `payments` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `routes`
--

DROP TABLE IF EXISTS `routes`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `routes` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `RouteName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `StartingPoint` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Destination` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Description` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Sacco` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `StandardDailyTarget` decimal(18,2) NOT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`)
) ENGINE=InnoDB AUTO_INCREMENT=4 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `routes`
--

LOCK TABLES `routes` WRITE;
/*!40000 ALTER TABLE `routes` DISABLE KEYS */;
INSERT INTO `routes` VALUES (1,'Nairobi - Thika Superhighway','Nairobi CBD','Thika Main Stage',NULL,'SuperMetro SACCO',10000.00,'Active','2026-09-22 07:21:48.064798',NULL),(2,'Nairobi - Kitengela Express','Nairobi CBD (Railways)','Kitengela Town',NULL,'Rembo Shuttle SACCO',9500.00,'Active','2026-09-22 07:21:48.065016',NULL),(3,'Nairobi - Rongai Fast Route','Nairobi CBD','Ongata Rongai',NULL,'Orokise SACCO',9000.00,'Active','2026-09-22 07:21:48.065017',NULL);
/*!40000 ALTER TABLE `routes` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `system_settings`
--

DROP TABLE IF EXISTS `system_settings`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `system_settings` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `SettingKey` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `SettingValue` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Category` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Description` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_system_settings_SettingKey` (`SettingKey`)
) ENGINE=InnoDB AUTO_INCREMENT=5 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `system_settings`
--

LOCK TABLES `system_settings` WRITE;
/*!40000 ALTER TABLE `system_settings` DISABLE KEYS */;
INSERT INTO `system_settings` VALUES (1,'DefaultCurrency','KES','Financial','Primary fleet operating currency','2026-09-22 07:21:47.772914',NULL),(2,'MatchingConfidenceThreshold','75','Matching','Minimum percentage score for pending review match','2026-09-22 07:21:47.773123',NULL),(3,'DocumentExpiryWarningDays','30','Alerts','Days ahead to alert on expiring documents','2026-09-22 07:21:47.773123',NULL),(4,'DefaultBank','Equity Bank','Banking','Default bank account for transaction imports','2026-09-22 07:21:47.773124',NULL);
/*!40000 ALTER TABLE `system_settings` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `vehicle_documents`
--

DROP TABLE IF EXISTS `vehicle_documents`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `vehicle_documents` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `VehicleId` int NOT NULL,
  `DocumentName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `DocumentType` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `DocumentNumber` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IssueDate` datetime(6) NOT NULL,
  `ExpiryDate` datetime(6) NOT NULL,
  `FilePath` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_vehicle_documents_ExpiryDate` (`ExpiryDate`),
  KEY `IX_vehicle_documents_VehicleId` (`VehicleId`),
  CONSTRAINT `FK_vehicle_documents_vehicles_VehicleId` FOREIGN KEY (`VehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=9 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `vehicle_documents`
--

LOCK TABLES `vehicle_documents` WRITE;
/*!40000 ALTER TABLE `vehicle_documents` DISABLE KEYS */;
INSERT INTO `vehicle_documents` VALUES (1,1,'Commercial PSV Insurance','Insurance','INS-89321','2026-01-10 00:00:00.000000','2026-10-06 07:21:48.390228',NULL,NULL,'2026-09-22 07:21:48.389915',NULL),(2,2,'NTSA Annual Inspection','Inspection','NTSA-2026-99','2025-10-01 00:00:00.000000','2026-11-06 07:21:48.390544',NULL,NULL,'2026-09-22 07:21:48.390543',NULL),(3,3,'Speed Governor Certificate','SpeedGovernor','SP-4491','2026-02-20 00:00:00.000000','2026-09-28 07:21:48.390545',NULL,NULL,'2026-09-22 07:21:48.390545',NULL),(4,4,'Road Transport Licence','RoadLicence','RTL-2201','2025-09-15 00:00:00.000000','2026-09-20 07:21:48.390551',NULL,NULL,'2026-09-22 07:21:48.390545',NULL),(6,2,'Inspection','Inspection','NTSA-TODAY-01','2025-10-08 00:00:00.000000','2026-10-08 00:00:00.000000',NULL,'Annual NTSA Inspection due today','2026-10-08 08:39:42.888810',NULL),(7,1,'SpeedGovernor','SpeedGovernor','SG-2DAYS-02','2025-10-08 00:00:00.000000','2026-10-10 00:00:00.000000',NULL,'Speed governor calibration due in 2 days','2026-10-08 08:39:43.106727',NULL),(8,3,'TlbLicence','Other','TLB-7DAYS-03','2025-10-08 00:00:00.000000','2026-10-14 00:00:00.000000',NULL,'TLB Operating License 1 week notice','2026-10-08 08:39:43.153828',NULL);
/*!40000 ALTER TABLE `vehicle_documents` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Table structure for table `vehicles`
--

DROP TABLE IF EXISTS `vehicles`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `vehicles` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `RegistrationNumber` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Make` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Model` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Year` int NOT NULL,
  `ChassisNumber` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `EngineNumber` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `RouteId` int DEFAULT NULL,
  `Sacco` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `VehicleType` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Capacity` int NOT NULL,
  `CurrentMileage` int NOT NULL,
  `ExpectedDailyRemittance` decimal(18,2) NOT NULL,
  `ExpectedWeeklyRemittance` decimal(18,2) NOT NULL,
  `Status` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `PurchaseDate` datetime(6) DEFAULT NULL,
  `PurchasePrice` decimal(18,2) DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_vehicles_RegistrationNumber` (`RegistrationNumber`),
  KEY `IX_vehicles_RouteId` (`RouteId`),
  CONSTRAINT `FK_vehicles_routes_RouteId` FOREIGN KEY (`RouteId`) REFERENCES `routes` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=6 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Dumping data for table `vehicles`
--

LOCK TABLES `vehicles` WRITE;
/*!40000 ALTER TABLE `vehicles` DISABLE KEYS */;
INSERT INTO `vehicles` VALUES (1,'KDA 123A','Toyota','HiAce GL',2021,NULL,NULL,1,'SuperMetro SACCO','14-Seater',14,82400,10000.00,60000.00,'Active','2022-03-15 00:00:00.000000',3850000.00,NULL,'2026-09-22 07:21:48.134876',NULL),(2,'KCB 456B','Nissan','NV350 Urvan',2020,NULL,NULL,2,'Rembo Shuttle SACCO','14-Seater',14,115000,7500.00,45000.00,'Active',NULL,NULL,NULL,'2026-09-22 07:21:48.135699',NULL),(3,'KDG 789C','Toyota','HiAce Shark',2023,NULL,NULL,3,'Orokise SACCO','14-Seater',14,34000,9000.00,54000.00,'Active','2023-08-20 00:00:00.000000',4200000.00,NULL,'2026-09-22 07:21:48.135700',NULL),(4,'KDE 234D','Isuzu','NQR Bus',2019,NULL,NULL,1,'SuperMetro SACCO','33-Seater',33,168000,18000.00,108000.00,'UnderMaintenance','2020-01-10 00:00:00.000000',5200000.00,NULL,'2026-09-22 07:21:48.135707',NULL),(5,'KXX 266X','Toyota','HiAce',2026,NULL,NULL,NULL,NULL,'Matatu',14,0,0.00,0.00,'Active',NULL,NULL,NULL,'2026-09-24 07:07:14.904022',NULL);
/*!40000 ALTER TABLE `vehicles` ENABLE KEYS */;
UNLOCK TABLES;

--
-- Dumping routines for database 'fleetledger_staging'
--
/*!40103 SET TIME_ZONE=@OLD_TIME_ZONE */;

/*!40101 SET SQL_MODE=@OLD_SQL_MODE */;
/*!40014 SET FOREIGN_KEY_CHECKS=@OLD_FOREIGN_KEY_CHECKS */;
/*!40014 SET UNIQUE_CHECKS=@OLD_UNIQUE_CHECKS */;
/*!40101 SET CHARACTER_SET_CLIENT=@OLD_CHARACTER_SET_CLIENT */;
/*!40101 SET CHARACTER_SET_RESULTS=@OLD_CHARACTER_SET_RESULTS */;
/*!40101 SET COLLATION_CONNECTION=@OLD_COLLATION_CONNECTION */;
/*!40111 SET SQL_NOTES=@OLD_SQL_NOTES */;

-- Dump completed on 2026-10-13 10:24:26
