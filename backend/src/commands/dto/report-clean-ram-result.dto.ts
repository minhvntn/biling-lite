import { Type } from 'class-transformer';
import { IsNumber, IsOptional, IsString, Max, Min } from 'class-validator';

export class ReportCleanRamResultDto {
  @IsOptional()
  @IsString()
  requestId?: string;

  @IsOptional()
  @IsString()
  source?: string;

  @Type(() => Number)
  @IsNumber()
  @Min(0)
  freedMb!: number;

  @Type(() => Number)
  @IsNumber()
  @Min(0)
  totalMb!: number;

  @Type(() => Number)
  @IsNumber()
  @Min(0)
  availableMb!: number;

  @Type(() => Number)
  @IsNumber()
  @Min(0)
  @Max(100)
  usedPercentBefore!: number;

  @Type(() => Number)
  @IsNumber()
  @Min(0)
  @Max(100)
  usedPercentAfter!: number;

  @IsOptional()
  @Type(() => Number)
  @IsNumber()
  @Min(0)
  trimmedProcesses?: number;
}
