import { Type } from 'class-transformer';
import { IsInt, IsOptional, IsString, Max, MaxLength, Min } from 'class-validator';

export class RequestCommandDto {
  @IsOptional()
  @IsString()
  @MaxLength(100)
  requestedBy?: string;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(160)
  @Max(1920)
  maxWidth?: number;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(15)
  @Max(95)
  jpegQuality?: number;
}
